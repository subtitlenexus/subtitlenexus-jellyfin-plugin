using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SubtitleNexus.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleNexus.Services;




public enum GenerationResult
{
    
    Skipped,

    
    Cached,

    
    Generated,

    
    Error,
}






public class SubtitleGenerator
{
    private const int PollIntervalSeconds = 20;
    private const int PollMaxWaitSeconds = 60 * 45; 
    private const int InitialPollDelaySeconds = 15;

    private readonly NexusApiClient _api;
    private readonly NexusHasher _hasher;
    private readonly AudioExtractor _audioExtractor;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<SubtitleGenerator> _logger;

    
    
    
    
    
    
    
    
    public SubtitleGenerator(
        NexusApiClient api,
        NexusHasher hasher,
        AudioExtractor audioExtractor,
        IFileSystem fileSystem,
        ILogger<SubtitleGenerator> logger)
    {
        _api = api;
        _hasher = hasher;
        _audioExtractor = audioExtractor;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    
    
    
    
    
    
    
    public static string SubtitleOutputPath(string videoPath, string language)
    {
        var dir = Path.GetDirectoryName(videoPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        return Path.Combine(dir, $"{stem}.{language}.srt");
    }

    
    
    
    
    
    
    
    public static bool HasSidecarSrt(string videoPath, string language) =>
        File.Exists(SubtitleOutputPath(videoPath, language));

    
    
    
    
    
    
    
    public async Task<GenerationResult> ProcessItemAsync(
        BaseItem item,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _logger.LogError("Subtitle Nexus API key is not set. Configure it in the plugin settings.");
            return GenerationResult.Error;
        }

        _api.Configure(config.ApiKey, config.Domain);

        var videoPath = item.Path;
        if (string.IsNullOrEmpty(videoPath) || !File.Exists(videoPath))
        {
            _logger.LogWarning("Item {Name} ({Id}) has no file on disk", item.Name, item.Id);
            return GenerationResult.Skipped;
        }

        var outPath = SubtitleOutputPath(videoPath, config.SubtitleLanguage);
        var duration = (int)(item.RunTimeTicks.HasValue
            ? TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds
            : 0);

        _logger.LogInformation("Processing: {File} ({Duration}s)", Path.GetFileName(videoPath), duration);

        string fileHash;
        string fileHashSha256;
        try
        {
            fileHash = _hasher.OsHash(videoPath);
            fileHashSha256 = _hasher.Sha256Endpoints(videoPath);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Hash failed for {Path}", videoPath);
            return GenerationResult.Error;
        }

        
        if (!config.DisableSubtitleSearch)
        {
            var scope = config.IgnoreCommunitySubs ? "own" : "all";
            try
            {
                var res = await _api.SearchAsync(fileHash, config.Model, config.SubtitleLanguage, scope, cancellationToken)
                    .ConfigureAwait(false);
                var firstId = ExtractFirstSubtitleId(res);
                if (!string.IsNullOrEmpty(firstId))
                {
                    _logger.LogInformation("Cache hit: {Id}", firstId);
                    await DownloadSubtitleAsync(firstId!, outPath, config.AutoPurchasePastDailyLimit, cancellationToken)
                        .ConfigureAwait(false);
                    await NotifyItemUpdatedAsync(item, cancellationToken).ConfigureAwait(false);
                    return GenerationResult.Cached;
                }
            }
            catch (NexusApiException ex)
            {
                _logger.LogWarning("Cache search failed ({Code}): {Message}", ex.Code, ex.Message);
            }
        }

        
        var tmpDir = Path.Combine(Path.GetTempPath(), "subtitle-nexus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var audioPath = Path.Combine(
                tmpDir,
                Path.GetFileNameWithoutExtension(videoPath) + "." + AudioExtractor.AudioExtension);

            _logger.LogInformation("Extracting audio...");
            var ffmpeg = _audioExtractor.ResolveFfmpegPath(config.FfmpegPath);
            await _audioExtractor.ExtractAsync(videoPath, audioPath, ffmpeg, cancellationToken).ConfigureAwait(false);

            var audioSize = new FileInfo(audioPath).Length;
            _logger.LogInformation(
                "Uploading audio ({Size} MB)...",
                (audioSize / 1048576.0).ToString("F1", CultureInfo.InvariantCulture));

            var startResp = await _api.UploadStartAsync(
                Path.GetFileName(audioPath),
                AudioExtractor.AudioContentType,
                audioSize,
                duration,
                config.AudioLanguage,
                cancellationToken).ConfigureAwait(false);

            var uploadId = GetStringProp(startResp, "upload_id")
                ?? throw new InvalidOperationException("upload_start response missing upload_id");
            var presignedUrl = GetStringProp(startResp, "presigned_url")
                ?? throw new InvalidOperationException("upload_start response missing presigned_url");

            await _api.UploadToS3Async(presignedUrl, audioPath, AudioExtractor.AudioContentType, cancellationToken)
                .ConfigureAwait(false);
            await _api.UploadFinishAsync(uploadId, cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("Submitting subtitle request...");
            var submitResp = await _api.SubmitSubtitleRequestAsync(
                uploadId,
                fileHash,
                fileHashSha256,
                config.AudioLanguage,
                config.SubtitleLanguage,
                config.Model,
                config.Visibility,
                cancellationToken).ConfigureAwait(false);

            var subtitleId = GetStringProp(submitResp, "subtitle_id")
                ?? throw new InvalidOperationException("submit response missing subtitle_id");
            _logger.LogInformation("Subtitle request: {Id}", subtitleId);

            _logger.LogInformation("Waiting for transcription...");
            await PollAndStreamAsync(subtitleId, outPath, item, config.AutoPurchasePastDailyLimit, cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation("Downloading final SRT...");
            await DownloadSubtitleAsync(subtitleId, outPath, config.AutoPurchasePastDailyLimit, cancellationToken)
                .ConfigureAwait(false);
            _logger.LogInformation("Wrote: {File}", Path.GetFileName(outPath));

            await NotifyItemUpdatedAsync(item, cancellationToken).ConfigureAwait(false);
            return GenerationResult.Generated;
        }
        finally
        {
            try
            {
                Directory.Delete(tmpDir, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not clean tmp dir {Dir}", tmpDir);
            }
        }
    }

    
    
    
    
    
    
    private async Task PollAndStreamAsync(
        string subtitleId,
        string outPath,
        BaseItem item,
        bool autoPurchase,
        CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(InitialPollDelaySeconds), ct).ConfigureAwait(false);
        int elapsed = InitialPollDelaySeconds;
        int lastProgress = -1;
        bool hasFileSeen = false;

        while (elapsed < PollMaxWaitSeconds)
        {
            JsonElement? status;
            try
            {
                status = await _api.PollStatusAsync(subtitleId, ct).ConfigureAwait(false);
            }
            catch (NexusApiException ex)
            {
                _logger.LogWarning("Poll error: {Message}", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(PollIntervalSeconds), ct).ConfigureAwait(false);
                elapsed += PollIntervalSeconds;
                continue;
            }

            int progress = GetIntProp(status, "progress") ?? 0;
            string? state = GetStringProp(status, "status");
            bool hasFile = GetBoolProp(status, "has_file") ?? false;

            if (progress != lastProgress)
            {
                _logger.LogDebug("{Id} progress={Progress}% status={State} has_file={HasFile}",
                    subtitleId, progress, state, hasFile);
                lastProgress = progress;
            }

            if (string.Equals(state, "FAILED", StringComparison.OrdinalIgnoreCase))
            {
                var errorType = GetStringProp(status, "error_type") ?? "unknown";
                throw new NexusApiException($"Subtitle request FAILED: {errorType}");
            }

            if (hasFile)
            {
                try
                {
                    await DownloadSubtitleAsync(subtitleId, outPath, autoPurchase, ct).ConfigureAwait(false);
                    var size = new FileInfo(outPath).Length;
                    _logger.LogInformation("Streamed SRT update ({Size} bytes, progress={Progress}%)", size, progress);

                    if (!hasFileSeen)
                    {
                        hasFileSeen = true;
                        await NotifyItemUpdatedAsync(item, ct).ConfigureAwait(false);
                    }
                }
                catch (NexusApiException ex)
                {
                    _logger.LogWarning("Streaming download failed: {Message}", ex.Message);
                }
            }

            if (string.Equals(state, "COMPLETED", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(PollIntervalSeconds), ct).ConfigureAwait(false);
            elapsed += PollIntervalSeconds;
        }

        throw new NexusApiException($"Polling exceeded {PollMaxWaitSeconds}s for {subtitleId}");
    }

    private async Task DownloadSubtitleAsync(
        string subtitleId,
        string outPath,
        bool autoPurchase,
        CancellationToken ct)
    {
        JsonElement? linkResp;
        try
        {
            linkResp = await _api.DownloadLinkAsync(subtitleId, 3600, ct).ConfigureAwait(false);
        }
        catch (NexusApiException ex) when (ex.Status == HttpStatusCode.PaymentRequired && autoPurchase)
        {
            _logger.LogInformation("Daily limit hit, purchasing subtitle {Id}", subtitleId);
            await _api.PurchaseAsync(subtitleId, ct).ConfigureAwait(false);
            linkResp = await _api.DownloadLinkAsync(subtitleId, 3600, ct).ConfigureAwait(false);
        }

        var url = GetStringProp(linkResp, "download_link")
            ?? throw new NexusApiException("No download_link in response");

        await _api.DownloadFileAsync(url, outPath, ct).ConfigureAwait(false);
    }

    
    
    
    
    private async Task NotifyItemUpdatedAsync(BaseItem item, CancellationToken ct)
    {
        try
        {
            var options = new MetadataRefreshOptions(new DirectoryService(_fileSystem))
            {
                MetadataRefreshMode = MetadataRefreshMode.ValidationOnly,
                ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
                ReplaceAllMetadata = false,
                ReplaceAllImages = false,
            };
            await item.RefreshMetadata(options, ct).ConfigureAwait(false);
            _logger.LogInformation("Refreshed item to pick up sidecar SRT");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Refresh trigger failed (caption is on disk)");
        }
    }

    

    private static string? ExtractFirstSubtitleId(JsonElement? el)
    {
        if (el is null || el.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!el.Value.TryGetProperty("subtitle_ids", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                return item.GetString();
            }
        }

        return null;
    }

    private static string? GetStringProp(JsonElement? el, string name)
    {
        if (el is null || el.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!el.Value.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
    }

    private static int? GetIntProp(JsonElement? el, string name)
    {
        if (el is null || el.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!el.Value.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out var i) ? i : null,
            JsonValueKind.String => int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null,
            _ => null,
        };
    }

    private static bool? GetBoolProp(JsonElement? el, string name)
    {
        if (el is null || el.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!el.Value.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }
}
