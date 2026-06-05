using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.SubtitleNexus.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleNexus.ScheduledTasks;






public class ScanLibraryTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly SubtitleGenerator _generator;
    private readonly ILogger<ScanLibraryTask> _logger;

    
    
    
    
    
    
    public ScanLibraryTask(
        ILibraryManager libraryManager,
        SubtitleGenerator generator,
        ILogger<ScanLibraryTask> logger)
    {
        _libraryManager = libraryManager;
        _generator = generator;
        _logger = logger;
    }

    
    public string Name => "Generate Missing Subtitles (Subtitle Nexus)";

    
    public string Key => "SubtitleNexusScanLibrary";

    
    public string Description =>
        "Scans the library for videos missing a sidecar SRT in the configured " +
        "subtitle language and generates one via subtitlenexus.com.";

    
    public string Category => "Subtitle Nexus";

    
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Enumerable.Empty<TaskTriggerInfo>();

    
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null)
        {
            _logger.LogError("Plugin instance not initialized");
            return;
        }

        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _logger.LogError("Subtitle Nexus API key is not set. Configure it in Dashboard -> Plugins -> Subtitle Nexus.");
            return;
        }

        var language = string.IsNullOrWhiteSpace(config.SubtitleLanguage) ? "en" : config.SubtitleLanguage;
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
            IsVirtualItem = false,
            MediaTypes = new[] { MediaType.Video },
            Recursive = true,
        };

        List<BaseItem> items;
        try
        {
            items = _libraryManager.GetItemList(query);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enumerate library items");
            return;
        }

        
        var candidates = items
            .Where(it => !string.IsNullOrEmpty(it.Path)
                         && File.Exists(it.Path)
                         && !SubtitleGenerator.HasSidecarSrt(it.Path, language))
            .ToList();

        _logger.LogInformation(
            "Library scan: {Total} items, {Candidates} missing .{Lang}.srt",
            items.Count, candidates.Count, language);

        if (candidates.Count == 0)
        {
            progress.Report(100.0);
            return;
        }

        var maxParallel = Math.Max(1, config.MaxParallelJobs);
        using var sem = new SemaphoreSlim(maxParallel, maxParallel);

        int completed = 0;
        var lockObj = new object();

        var tasks = candidates.Select(async item =>
        {
            await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                _logger.LogInformation(
                    "[{Done}/{Total}] {Name}",
                    completed + 1,
                    candidates.Count,
                    item.Name);

                var result = await _generator
                    .ProcessItemAsync(item, config, cancellationToken)
                    .ConfigureAwait(false);

                _logger.LogInformation(
                    "Item {Name} -> {Result}",
                    item.Name,
                    result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed processing {Name}", item.Name);
            }
            finally
            {
                int done;
                lock (lockObj)
                {
                    completed++;
                    done = completed;
                }

                progress.Report(done * 100.0 / candidates.Count);
                sem.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        progress.Report(100.0);
    }
}
