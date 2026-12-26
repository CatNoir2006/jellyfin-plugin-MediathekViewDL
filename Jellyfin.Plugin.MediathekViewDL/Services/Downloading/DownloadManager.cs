using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading;

/// <summary>
/// Service responsible for executing download jobs.
/// </summary>
public class DownloadManager : IDownloadManager
{
    private readonly ILogger<DownloadManager> _logger;
    private readonly IEnumerable<IDownloadHandler> _downloadHandlers;
    private readonly IUrlValidationService _urlValidationService;
    private readonly IHlsLiveStreamDetector _liveStreamDetector;
    private readonly IDownloadSizeEstimator _sizeEstimator;
    private readonly IDiskSpaceGuard _diskSpaceGuard;
    private readonly IEmbeddedMetadataReader _metadataReader;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadManager"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="downloadHandlers">The download handlers.</param>
    /// <param name="urlValidationService">The URL validation service.</param>
    /// <param name="liveStreamDetector">Tells HLS recordings apart from live streams.</param>
    /// <param name="sizeEstimator">Finds out how large a video will be.</param>
    /// <param name="diskSpaceGuard">Keeps the configured minimum of disk space free.</param>
    /// <param name="metadataReader">Reads the language of a video that is already there.</param>
    public DownloadManager(
        ILogger<DownloadManager> logger,
        IEnumerable<IDownloadHandler> downloadHandlers,
        IUrlValidationService urlValidationService,
        IHlsLiveStreamDetector liveStreamDetector,
        IDownloadSizeEstimator sizeEstimator,
        IDiskSpaceGuard diskSpaceGuard,
        IEmbeddedMetadataReader metadataReader)
    {
        _logger = logger;
        _downloadHandlers = downloadHandlers;
        _urlValidationService = urlValidationService;
        _liveStreamDetector = liveStreamDetector;
        _sizeEstimator = sizeEstimator;
        _diskSpaceGuard = diskSpaceGuard;
        _metadataReader = metadataReader;
    }

    /// <summary>
    /// Executes a single download job.
    /// </summary>
    /// <param name="job">The job to execute.</param>
    /// <param name="progress">The progress reporter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result of the download job with per-item details, also if it was cancelled.</returns>
    public async Task<DownloadJobResult> ExecuteJobAsync(DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting download job for '{Title}'.", job.Title);

        // Whatever happens, the files saved until then still have to be finished.
        var itemResults = new List<DownloadItemResult>();
        try
        {
            var success = await ExecuteItemsAsync(job, itemResults, progress, cancellationToken).ConfigureAwait(false);
            return new DownloadJobResult { Success = success, IsCancelled = !success && cancellationToken.IsCancellationRequested, ItemResults = itemResults };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DownloadJobResult { IsCancelled = true, ItemResults = itemResults };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during download job '{Title}'.", job.Title);
            return new DownloadJobResult { ErrorMessage = ex.Message, ItemResults = itemResults };
        }
    }

    private static bool RunsThroughFFmpeg(DownloadItem item) => item.JobType is DownloadType.FFmpegDownload or DownloadType.AudioExtraction;

    /// <summary>
    /// Finds out why the file that is already there does not count as this one. It can have been saved in another language, or
    /// from another programme with the same title, after this job had been planned.
    /// </summary>
    private async Task<string?> FindObstacleAsync(DownloadItem item, DownloadJob job, CancellationToken cancellationToken)
    {
        if (item.JobType == DownloadType.SubtitleDownload || job.MediaMetadata is not { } wanted)
        {
            return null;
        }

        var (existing, isUnreadable) = await _metadataReader.TryReadAsync(item.DestinationPath, cancellationToken).ConfigureAwait(false);
        if (Programme.Of(existing) is { } programme && Programme.Of(wanted)?.IsOther(programme) == true)
        {
            return "Unter diesem Namen gibt es schon eine andere Sendung.";
        }

        // Links and soundtracks have the language in their name.
        return item.JobType != DownloadType.FFmpegDownload ? null
            : isUnreadable ? "Das vorhandene Video kann gerade nicht gelesen werden."
            : existing?.HasLanguageOf(wanted) == false ? "Unter diesem Namen gibt es schon ein Video in einer anderen Sprache."
            : null;
    }

    /// <summary>
    /// Downloads the files of a job, one after the other.
    /// </summary>
    /// <returns>Whether all of them are there, except for subtitles the broadcaster does not have.</returns>
    private async Task<bool> ExecuteItemsAsync(DownloadJob job, List<DownloadItemResult> itemResults, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var overallSuccess = true;
        foreach (var item in job.DownloadItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogInformation("Processing download item: {Type} -> {Path}", item.JobType, item.DestinationPath);
            if (File.Exists(item.DestinationPath))
            {
                if (await FindObstacleAsync(item, job, cancellationToken).ConfigureAwait(false) is { } obstacle)
                {
                    _logger.LogWarning("Cannot save '{Title}' as '{Path}': {Reason}", job.Title, item.DestinationPath, obstacle);
                    itemResults.Add(new DownloadItemResult { DestinationPath = item.DestinationPath, JobType = item.JobType, Success = false, ErrorMessage = obstacle });
                    return false;
                }

                _logger.LogDebug("File '{Path}' already exists. Skipping download.", item.DestinationPath);
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = true,
                    Skipped = true
                });
                continue;
            }

            try
            {
                bool isValidUrl = await _urlValidationService.ValidateUrlAsync(item.SourceUrl, cancellationToken).ConfigureAwait(false)
                    || await TryZdfMirrorAsync(item, cancellationToken).ConfigureAwait(false);
                if (!isValidUrl && item.JobType == DownloadType.SubtitleDownload)
                {
                    // Trying again would not help: the episode would be new in every run, although its video is there.
                    _logger.LogWarning("'{Title}' stays without the subtitle '{Url}', the broadcaster does not have it.", job.Title, item.SourceUrl);
                    itemResults.Add(new DownloadItemResult { DestinationPath = item.DestinationPath, JobType = item.JobType, Success = false, ErrorMessage = "Der Sender hat diesen Untertitel nicht (mehr)." });
                    continue;
                }

                if (!isValidUrl)
                {
                    _logger.LogError("Invalid URL: {Url}", item.SourceUrl);
                    overallSuccess = false;
                    itemResults.Add(new DownloadItemResult
                    {
                        DestinationPath = item.DestinationPath,
                        JobType = item.JobType,
                        Success = false,
                        ErrorMessage = $"Ungültige URL: {item.SourceUrl}"
                    });
                    continue;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "URL validation failed for {Url}", item.SourceUrl);
                overallSuccess = false;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = false,
                    ErrorMessage = $"URL-Validierung fehlgeschlagen: {ex.Message}"
                });
                continue;
            }

            // An announced programme can still point at the broadcaster's live stream: ffmpeg would
            // record it without end and block every job queued behind it. Skipped for now - the next
            // subscription run tries again, by then the recording is usually listed.
            if (await IsLiveStreamAsync(item, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "'{Url}' for '{Title}' is a live stream, not a recording - skipping it for now. The next subscription run will try again.",
                    item.SourceUrl,
                    job.Title);
                overallSuccess = false;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = false,
                    ErrorMessage = "Livestream statt Aufzeichnung - übersprungen, wird beim nächsten Abo-Lauf erneut versucht."
                });
                break;
            }

            var directory = Path.GetDirectoryName(item.DestinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create directory '{Directory}'.", directory);
                    overallSuccess = false;
                    itemResults.Add(new DownloadItemResult
                    {
                        DestinationPath = item.DestinationPath,
                        JobType = item.JobType,
                        Success = false,
                        ErrorMessage = $"Verzeichnis konnte nicht erstellt werden: {ex.Message}"
                    });
                    continue;
                }
            }

            var handler = _downloadHandlers.FirstOrDefault(h => h.CanHandle(item.JobType));
            if (handler != null)
            {
                var (itemSuccess, shortage) = await ExecuteItemAsync(handler, item, job, progress, cancellationToken).ConfigureAwait(false);
                overallSuccess &= itemSuccess;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = itemSuccess,
                    ErrorMessage = itemSuccess ? null : shortage ?? $"Download fehlgeschlagen ({item.JobType})"
                });

                // A subtitle is of no use without its video. The next subscription run tries both again.
                if (shortage is not null)
                {
                    break;
                }
            }
            else
            {
                _logger.LogError("No handler found for download type: {Type}", item.JobType);
                overallSuccess = false;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = false,
                    ErrorMessage = $"Kein Handler für Typ '{item.JobType}' gefunden"
                });
            }
        }

        if (overallSuccess)
        {
            progress.Report(100);
        }

        return overallSuccess;
    }

    /// <summary>
    /// Downloads a file, if there is room for it. The other handlers only write small files or check it themselves.
    /// </summary>
    /// <returns>Whether it worked, and what was missing if the disk space was the problem.</returns>
    private async Task<(bool Success, string? Shortage)> ExecuteItemAsync(
        IDownloadHandler handler,
        DownloadItem item,
        DownloadJob job,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        if (!RunsThroughFFmpeg(item))
        {
            return (await handler.ExecuteAsync(item, job, progress, cancellationToken).ConfigureAwait(false), null);
        }

        // Of a sound track, only a small part of the size is saved.
        long? size = null;
        if (item.JobType == DownloadType.FFmpegDownload)
        {
            TimeSpan? duration = job.MediaMetadata?.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            size = await _sizeEstimator.EstimateAsync(item.SourceUrl, duration, cancellationToken).ConfigureAwait(false);
        }

        if (_diskSpaceGuard.FindShortage(item, size) is { } missing)
        {
            _logger.LogError("Not downloading '{Title}': {Reason}", job.Title, missing);
            return (false, missing);
        }

        using var watch = _diskSpaceGuard.Watch(item, cancellationToken);
        try
        {
            var success = await handler.ExecuteAsync(item, job, progress, watch.Token).ConfigureAwait(false);
            return (success, success ? null : watch.Shortage);
        }
        catch (OperationCanceledException) when (watch.Shortage is not null && !cancellationToken.IsCancellationRequested)
        {
            return (false, watch.Shortage);
        }
    }

    /// <summary>
    /// ZDF serves the same files from two hosts (rodlzdf and nrodlzdf). When a file is missing on
    /// one, the same path on the other is tried before the job fails.
    /// </summary>
    /// <param name="item">The item; its <see cref="DownloadItem.SourceUrl"/> is switched to the other host when that one works.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when the other host has the file.</returns>
    private async Task<bool> TryZdfMirrorAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        if (!ZdfMirrorHost.TryGetMirrorUrl(item.SourceUrl, out var mirrorUrl) || mirrorUrl is null)
        {
            return false;
        }

        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(mirrorUrl, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not check ZDF's other server for '{Url}'.", mirrorUrl);
            return false;
        }

        _logger.LogInformation("'{Url}' is gone, but ZDF's other server still has the same file - using '{MirrorUrl}'.", item.SourceUrl, mirrorUrl);
        item.SourceUrl = mirrorUrl;
        return true;
    }

    /// <summary>
    /// Checks whether an item that runs through ffmpeg points at a live stream (an HLS playlist
    /// without end). Subtitles and .strm files are plain, short requests and are not checked.
    /// </summary>
    private Task<bool> IsLiveStreamAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        return RunsThroughFFmpeg(item)
            ? _liveStreamDetector.IsLiveStreamAsync(item.SourceUrl, cancellationToken)
            : Task.FromResult(false);
    }
}
