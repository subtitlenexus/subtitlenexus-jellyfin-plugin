using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleNexus.Services;






public class AudioExtractor
{
    
    public const string AudioContentType = "audio/mpeg";

    
    public const string AudioExtension = "mp3";

    private readonly ILogger<AudioExtractor> _logger;
    private readonly IMediaEncoder? _mediaEncoder;

    
    
    
    
    
    
    
    
    public AudioExtractor(ILogger<AudioExtractor> logger, IMediaEncoder? mediaEncoder = null)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
    }

    
    
    
    
    
    
    
    
    public string ResolveFfmpegPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return configuredPath;
        }

        try
        {
            var encoder = _mediaEncoder?.EncoderPath;
            if (!string.IsNullOrWhiteSpace(encoder))
            {
                return encoder!;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read IMediaEncoder.EncoderPath, falling back to PATH");
        }

        return "ffmpeg";
    }

    
    
    
    
    
    
    
    
    
    public async Task ExtractAsync(
        string videoPath,
        string outPath,
        string ffmpegPath,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-sn");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("16000");
        psi.ArgumentList.Add("-codec:a");
        psi.ArgumentList.Add("libmp3lame");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add("64k");
        psi.ArgumentList.Add(outPath);

        _logger.LogDebug("ffmpeg {Path} {Args}", psi.FileName, string.Join(" ", psi.ArgumentList));

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!proc.Start())
        {
            throw new InvalidOperationException("Failed to start ffmpeg process");
        }

        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
                
            }

            throw;
        }

        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0 || !File.Exists(outPath))
        {
            throw new InvalidOperationException(
                $"ffmpeg failed (exit={proc.ExitCode}): {stderr.Substring(0, Math.Min(stderr.Length, 500)).Trim()}");
        }
    }
}
