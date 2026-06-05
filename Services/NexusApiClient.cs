using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleNexus.Services;





public class NexusApiClient
{
    
    public const string ApplicationType = "jellyfin";

    
    public const int PipelineVersion = 2;

    
    
    
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly ILogger<NexusApiClient> _logger;

    private string _apiKey = string.Empty;
    private string _domain = "api.subtitlenexus.com";

    
    
    
    
    
    public NexusApiClient(HttpClient http, ILogger<NexusApiClient> logger)
    {
        _http = http;
        _logger = logger;
        _http.Timeout = TimeSpan.FromMinutes(10);
    }

    
    
    
    
    
    public void Configure(string apiKey, string? domain)
    {
        _apiKey = apiKey ?? string.Empty;
        _domain = string.IsNullOrWhiteSpace(domain) ? "api.subtitlenexus.com" : domain;
    }

    private Uri Url(string path) => new Uri($"https://{_domain}{path}");

    private HttpRequestMessage Build(HttpMethod method, string path, bool skipAuth, object? body)
    {
        var req = new HttpRequestMessage(method, Url(path));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!skipAuth)
        {
            req.Headers.Add("X-API-Key", _apiKey);
        }

        if (body != null)
        {
            var json = JsonSerializer.Serialize(body, JsonOpts);
            req.Content = new StringContent(json);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        return req;
    }

    private async Task<JsonElement?> RequestAsync(
        HttpMethod method,
        string path,
        object? body = null,
        bool skipAuth = false,
        CancellationToken cancellationToken = default)
    {
        using var req = Build(method, path, skipAuth, body);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string detail;
            try
            {
                detail = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                detail = string.Empty;
            }

            throw new NexusApiException(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1} -> {2}: {3}",
                    method,
                    path,
                    (int)resp.StatusCode,
                    Truncate(detail, 500)),
                resp.StatusCode,
                $"http_{(int)resp.StatusCode}");
        }

        if (resp.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max);

    

    
    public Task<JsonElement?> HealthAsync(CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, "/v1/health/", skipAuth: true, cancellationToken: ct);

    
    public Task<JsonElement?> ValidateKeyAsync(CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, "/v1/user/validate/", cancellationToken: ct);

    
    public Task<JsonElement?> UserInfoAsync(CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, "/v1/user/info/", cancellationToken: ct);

    
    public Task<JsonElement?> VersionsAsync(CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, "/v1/ai/versions/", cancellationToken: ct);

    

    
    public Task<JsonElement?> CostAsync(string version, string subtitleLanguage, int? durationSeconds = null, CancellationToken ct = default)
    {
        var qs = $"?version={Uri.EscapeDataString(version)}&subtitle_language={Uri.EscapeDataString(subtitleLanguage)}";
        if (durationSeconds.HasValue)
        {
            qs += $"&duration_seconds={durationSeconds.Value}";
        }

        return RequestAsync(HttpMethod.Get, "/v1/ai/subtitle-request/cost/" + qs, cancellationToken: ct);
    }

    
    public Task<JsonElement?> SearchAsync(string fileHash, string version, string language, string scope = "all", CancellationToken ct = default)
    {
        var qs =
            $"?file_hash={Uri.EscapeDataString(fileHash)}" +
            $"&version={Uri.EscapeDataString(version)}" +
            $"&language={Uri.EscapeDataString(language)}" +
            $"&scope={Uri.EscapeDataString(scope)}";
        return RequestAsync(HttpMethod.Get, "/v1/subtitle/search/" + qs, cancellationToken: ct);
    }

    

    
    public Task<JsonElement?> UploadStartAsync(
        string fileName,
        string contentType,
        long fileSize,
        int durationSeconds,
        string audioLanguage,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["file_name"] = fileName,
            ["content_type"] = contentType,
            ["file_size"] = fileSize,
            ["duration_seconds"] = durationSeconds,
            ["upload_type"] = "simple",
            ["audio_language"] = audioLanguage,
            ["application_type"] = ApplicationType,
        };
        return RequestAsync(HttpMethod.Post, "/v1/async-upload/av/start/", body, cancellationToken: ct);
    }

    
    public async Task UploadToS3Async(string presignedUrl, string filePath, string contentType, CancellationToken ct = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var req = new HttpRequestMessage(HttpMethod.Put, presignedUrl) { Content = content };

        
        
        
        
        using var bare = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var resp = await bare.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new NexusApiException(
                $"S3 PUT failed: {(int)resp.StatusCode} {Truncate(text, 200)}",
                resp.StatusCode,
                $"s3_{(int)resp.StatusCode}");
        }
    }

    
    public Task<JsonElement?> UploadFinishAsync(string uploadId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["upload_id"] = uploadId,
            ["upload_type"] = "simple",
        };
        return RequestAsync(HttpMethod.Post, "/v1/async-upload/av/finish/", body, cancellationToken: ct);
    }

    

    
    public Task<JsonElement?> SubmitSubtitleRequestAsync(
        string uploadId,
        string fileHash,
        string fileHashSha256,
        string audioLanguage,
        string subtitleLanguage,
        string version,
        string visibility,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["upload_id"] = uploadId,
            ["file_hash"] = fileHash,
            ["file_hash_sha256"] = fileHashSha256,
            ["audio_language"] = audioLanguage,
            ["subtitle_language"] = subtitleLanguage,
            ["version"] = version,
            ["pipeline_version"] = PipelineVersion,
            ["application_type"] = ApplicationType,
            ["visibility"] = visibility,
            ["auto_route"] = true,
        };
        return RequestAsync(HttpMethod.Post, "/v1/ai/subtitle-request/", body, cancellationToken: ct);
    }

    
    public Task<JsonElement?> PollStatusAsync(string subtitleId, CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, $"/v1/ai/subtitle-request/?subtitle_id={Uri.EscapeDataString(subtitleId)}", cancellationToken: ct);

    
    public Task<JsonElement?> DownloadLinkAsync(string subtitleId, int expirationSeconds = 3600, CancellationToken ct = default) =>
        RequestAsync(
            HttpMethod.Get,
            $"/v1/subtitle/download/?subtitle_id={Uri.EscapeDataString(subtitleId)}&expiration_s={expirationSeconds}",
            cancellationToken: ct);

    
    public Task<JsonElement?> PurchaseAsync(string subtitleId, CancellationToken ct = default) =>
        RequestAsync(
            HttpMethod.Post,
            "/v1/subtitle/purchase/",
            new Dictionary<string, object?> { ["subtitle_id"] = subtitleId },
            cancellationToken: ct);

    
    
    
    
    
    
    public async Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        using var bare = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using var resp = await bare.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }
}




public class NexusApiException : Exception
{
    
    
    
    
    
    
    public NexusApiException(string message, HttpStatusCode? status = null, string? code = null)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    
    public HttpStatusCode? Status { get; }

    
    public string? Code { get; }
}
