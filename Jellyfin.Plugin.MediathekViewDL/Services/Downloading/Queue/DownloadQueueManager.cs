using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Finishing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;

/// <summary>
/// Manages the download queue and execution.
/// </summary>
public sealed class DownloadQueueManager : IDownloadQueueManager, IDisposable
{
    private readonly ConcurrentDictionary<Guid, ActiveDownload> _activeDownloads = new();
    private readonly Channel<ActiveDownload> _queueChannel;
    private readonly object _semaphoreLock = new();
    private readonly object _queueLock = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DownloadQueueManager> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _queueProcessor;

    // Guards the status of all downloads.
    private readonly object _statusLock = new();
    private int _scanHolders;
    private bool _isScanDue;
    private DynamicSemaphore? _semaphore;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadQueueManager"/> class.
    /// </summary>
    /// <param name="scopeFactory">The service scope factory.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    public DownloadQueueManager(
        IServiceScopeFactory scopeFactory,
        ILogger<DownloadQueueManager> logger,
        IConfigurationProvider configurationProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _configurationProvider = configurationProvider;
        Plugin.ConfigurationSaved += OnConfigurationSaved;

        _queueChannel = Channel.CreateUnbounded<ActiveDownload>();
        _queueProcessor = Task.Run(ProcessQueueAsync);
    }

    /// <summary>
    /// Gets the concurrency semaphore, creating it on first use so the configured
    /// limit is read after the plugin configuration has been applied.
    /// </summary>
    /// <returns>The dynamic concurrency semaphore.</returns>
    private DynamicSemaphore GetSemaphore()
    {
        lock (_semaphoreLock)
        {
            if (_semaphore is null)
            {
                var limit = GetParallelDownloadLimit();
                _semaphore = new DynamicSemaphore(limit);
                _logger.LogInformation(
                    "Download queue initialized with a concurrency limit of {Limit} parallel download(s).",
                    limit);
            }

            return _semaphore;
        }
    }

    /// <inheritdoc />
    public QueueResult QueueJob(DownloadJob job, Guid? subscriptionId = null)
    {
        CleanupOldDownloads();

        lock (_queueLock)
        {
            // A job reaches the download history only once it has finished: the duplicate check of a
            // subscription run cannot see jobs that are still waiting or running, so running the same
            // subscription again (or a manual download of the same item) queued them a second time.
            var plannedPaths = PlannedPaths(job);
            var pending = _activeDownloads.Values.FirstOrDefault(d =>
                d.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Processing
                && string.Equals(d.Job.ItemId, job.ItemId, StringComparison.Ordinal)
                && PlannedPaths(d.Job).Overlaps(plannedPaths));
            if (pending is not null)
            {
                _logger.LogInformation("Not queueing '{Title}' again: it is still in the queue (ID: {Id}).", job.Title, pending.Id);
                return QueueResult.AlreadyQueued;
            }

            // Two subscriptions can want the same film in different languages, and the main video has no language in its name.
            // The second one would count as downloaded once the first one is there. The next run sees the file and names it differently.
            var sameName = _activeDownloads.Values.FirstOrDefault(d =>
                d.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Processing
                && !string.Equals(d.Job.ItemInfo.Language, job.ItemInfo.Language, StringComparison.Ordinal)
                && MainPaths(d.Job).Intersect(MainPaths(job), StringComparer.Ordinal).Any());
            if (sameName is not null)
            {
                _logger.LogInformation("'{Title}' waits for the next run: the queue has a version in another language with the same file name (ID: {Id}).", job.Title, sameName.Id);
                return QueueResult.NameTaken;
            }

            // Some episodes are listed twice. Side by side, both would load the whole video. One after the other, the second one
            // finds the file, or takes the place of the first one if that could not be loaded.
            var first = MainPaths(job).Select(FindPendingDownload).FirstOrDefault(found => found is not null);
            var activeDownload = new ActiveDownload { Job = job, Status = DownloadStatus.Queued, SubscriptionId = subscriptionId, WaitsFor = first };
            _activeDownloads.TryAdd(activeDownload.Id, activeDownload);
            if (first is not null)
            {
                _logger.LogInformation("'{Title}' (ID: {Id}) is only downloaded if the job that loads the same file fails (ID: {FirstId}).", job.Title, activeDownload.Id, first.Id);
                return QueueResult.QueuedAsFallback;
            }

            WriteToChannel(activeDownload);
            return QueueResult.Queued;
        }
    }

    private void WriteToChannel(ActiveDownload download)
    {
        if (_queueChannel.Writer.TryWrite(download))
        {
            _logger.LogInformation("Queued download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
            return;
        }

        _logger.LogError("Failed to write download job '{Title}' (ID: {Id}) to channel.", download.Job.Title, download.Id);
        SetStatus(download, DownloadStatus.Failed);
        download.ErrorMessage = "Internal error: Queue full or closed.";
    }

    // Whoever waits for one that never starts waits for the job before it instead: the cancelled one can leave the list any time.
    private void PassOn(ActiveDownload cancelled)
    {
        lock (_queueLock)
        {
            if (cancelled.WaitsFor is not { } first)
            {
                return;
            }

            foreach (var next in _activeDownloads.Values.Where(download => download.WaitsFor == cancelled))
            {
                next.WaitsFor = first;
            }
        }
    }

    // However it ended: if the file is there, the next one only adds its entry to the history.
    private void QueueNext(ActiveDownload ended)
    {
        lock (_queueLock)
        {
            foreach (var next in _activeDownloads.Values.Where(download => download.WaitsFor == ended).ToList())
            {
                next.WaitsFor = null;
                WriteToChannel(next);
            }
        }
    }

    /// <inheritdoc />
    public bool IsPending(string path) => FindPendingDownload(path) is not null;

    /// <inheritdoc />
    public DownloadJob? FindPending(string path) => FindPendingDownload(path)?.Job;

    private ActiveDownload? FindPendingDownload(string path) => _activeDownloads.Values
        .Where(download => !HasEnded(download) && PlannedPaths(download.Job).Contains(path))
        .MaxBy(download => download.CreatedAt);

    /// <summary>
    /// The files a job writes. Two jobs for the same item write the same files; jobs
    /// for the same item with other files (e.g. another audio track) are no duplicates.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <returns>The paths.</returns>
    internal static HashSet<string> PlannedPaths(DownloadJob job) =>
        job.DownloadItems
            .Select(i => i.DestinationPath)
            .Where(p => p.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> MainPaths(DownloadJob job) =>
        job.DownloadItems.Where(item => item.JobType != DownloadType.SubtitleDownload).Select(item => item.DestinationPath);

    private void CleanupOldDownloads()
    {
        // Remove downloads that are finished/failed/cancelled and older than 24 hours
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        var keysToRemove = _activeDownloads
            .Where(kvp => (kvp.Value.Status == DownloadStatus.Finished ||
                           kvp.Value.Status == DownloadStatus.Failed ||
                           kvp.Value.Status == DownloadStatus.Cancelled) &&
                          kvp.Value.CreatedAt < cutoff)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            _activeDownloads.TryRemove(key, out _);
        }
    }

    /// <inheritdoc />
    public void CancelJob(Guid id)
    {
        if (_activeDownloads.TryGetValue(id, out var download))
        {
            lock (_statusLock)
            {
                if (HasEnded(download))
                {
                    throw new InvalidOperationException($"Cannot cancel a download that is already in state '{download.Status}'.");
                }

                download.Status = DownloadStatus.Cancelled;
            }

            PassOn(download);
            download.Cts.Cancel();
            _logger.LogInformation("Cancelled download job '{Title}' (ID: {Id}).", download.Job.Title, id);
        }
        else
        {
            throw new KeyNotFoundException($"Download job with ID '{id}' not found.");
        }
    }

    /// <inheritdoc />
    public void CancelAllJobs()
    {
        _logger.LogInformation("Cancellation of all download jobs requested.");
        foreach (var download in _activeDownloads.Values)
        {
            lock (_statusLock)
            {
                if (HasEnded(download))
                {
                    continue;
                }

                download.Status = DownloadStatus.Cancelled;
            }

            try
            {
                download.Cts.Cancel();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
            }
        }
    }

    /// <inheritdoc />
    public void ClearInactiveJobs()
    {
        _logger.LogInformation("Clearing all inactive download jobs from list.");
        var keysToRemove = _activeDownloads
            .Where(kvp => kvp.Value.Status == DownloadStatus.Finished ||
                           kvp.Value.Status == DownloadStatus.Failed ||
                           kvp.Value.Status == DownloadStatus.Cancelled)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            _activeDownloads.TryRemove(key, out _);
        }
    }

    /// <inheritdoc />
    public IEnumerable<ActiveDownload> GetActiveDownloads()
    {
        return _activeDownloads.Values.OrderByDescending(d => d.CreatedAt);
    }

    /// <summary>
    /// Disposes the manager.
    /// </summary>
    public void Dispose()
    {
        Plugin.ConfigurationSaved -= OnConfigurationSaved;
        _shutdownCts.Cancel();

        // Jellyfin restarts within the same process. Without this, ffmpeg would go on until it is done, for nothing.
        foreach (var download in _activeDownloads.Values.Where(download => !HasEnded(download)))
        {
            download.Cts.Cancel();
        }

        _shutdownCts.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Gets the limit of simultaneous downloads from the plugin configuration, clamped to the range 1..10.
    /// </summary>
    /// <returns>The configured download concurrency limit.</returns>
    private int GetParallelDownloadLimit()
    {
        const int AbsoluteMaximum = 10;

        var configured = _configurationProvider.ConfigurationOrNull?.Download.MaxParallelDownloads ?? 1;
        var limit = Math.Clamp(configured, 1, AbsoluteMaximum);

        if (limit != configured)
        {
            _logger.LogWarning(
                "Configured MaxParallelDownloads value {Configured} is outside the supported range 1..{Maximum}. Using {Limit} instead.",
                configured,
                AbsoluteMaximum,
                limit);
        }

        return limit;
    }

    /// <summary>
    /// Handles plugin configuration updates by adjusting the concurrency limit without a restart.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="eventArgs">The event arguments.</param>
    private void OnConfigurationSaved(object? sender, EventArgs eventArgs)
    {
        try
        {
            var newLimit = GetParallelDownloadLimit();
            lock (_semaphoreLock)
            {
                if (_semaphore is null)
                {
                    // The semaphore is created lazily on first use and will pick up the
                    // current configuration at that point.
                    return;
                }

                var oldLimit = _semaphore.CurrentLimit;
                if (oldLimit == newLimit)
                {
                    return;
                }

                _semaphore.SetLimit(newLimit);
                _logger.LogInformation(
                    "Adjusted the parallel download limit to {NewLimit} (previous limit: {OldLimit}).",
                    newLimit,
                    oldLimit);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply the updated download concurrency limit.");
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            while (await _queueChannel.Reader.WaitToReadAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                while (_queueChannel.Reader.TryRead(out var download))
                {
                    if (download.Status == DownloadStatus.Cancelled)
                    {
                        QueueNext(download);
                        QueueLibraryScanIfDone();
                        continue;
                    }

                    await GetSemaphore().WaitAsync(_shutdownCts.Token).ConfigureAwait(false);

                    if (download.Status == DownloadStatus.Cancelled)
                    {
                        GetSemaphore().Release();
                        QueueNext(download);
                        QueueLibraryScanIfDone();
                        continue;
                    }

                    _ = Task.Run(
                        async () =>
                        {
                            try
                            {
                                await ExecuteDownloadAsync(download).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Error executing download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
                            }
                            finally
                            {
                                GetSemaphore().Release();
                            }

                            QueueNext(download);
                            QueueLibraryScanIfDone();
                        },
                        _shutdownCts.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in download queue loop.");
        }
    }

    /// <inheritdoc />
    public IDisposable HoldLibraryScan()
    {
        lock (_statusLock)
        {
            _scanHolders++;
        }

        return new ScanHolder(this);
    }

    private void ReleaseLibraryScan()
    {
        lock (_statusLock)
        {
            _scanHolders--;
            if (!_isScanDue)
            {
                return;
            }
        }

        QueueLibraryScanIfDone();
    }

    /// <summary>
    /// Asks for a library scan once no download is queued or running any more. How the last download ended does
    /// not matter: when it failed, the files of the others were never scanned.
    /// </summary>
    private void QueueLibraryScanIfDone()
    {
        lock (_statusLock)
        {
            if (!_activeDownloads.Values.All(HasEnded))
            {
                return;
            }

            if (_scanHolders > 0)
            {
                _isScanDue = true;
                return;
            }

            _isScanDue = false;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IDownloadFinisher>().ScanLibrary();
        }
        catch (Exception ex)
        {
            // Must not stop the queue.
            _logger.LogError(ex, "Could not queue the library scan.");
        }
    }

    private static bool HasEnded(ActiveDownload download) => download.Status is DownloadStatus.Finished or DownloadStatus.Failed or DownloadStatus.Cancelled;

    // Progress is reported asynchronously. Without the lock a late report could come in between and turn an ended
    // download back into a running one, and the queue would never count as drained again.
    private void SetStatus(ActiveDownload download, DownloadStatus status)
    {
        lock (_statusLock)
        {
            download.Status = status;
        }
    }

    private async Task ExecuteDownloadAsync(ActiveDownload download)
    {
        SetStatus(download, DownloadStatus.Downloading);

        _logger.LogInformation("Starting execution of download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);

        using var scope = _scopeFactory.CreateScope();
        var downloadManager = scope.ServiceProvider.GetRequiredService<IDownloadManager>();
        var finisher = scope.ServiceProvider.GetRequiredService<IDownloadFinisher>();

        var progress = new Progress<double>(p =>
        {
            download.Progress = p;

            // Reported asynchronously: a late report must not turn a finished download back into a running one.
            lock (_statusLock)
            {
                if (p > 90 && download.Status == DownloadStatus.Downloading)
                {
                    download.Status = DownloadStatus.Processing;
                }
            }
        });

        try
        {
            var result = await downloadManager.ExecuteJobAsync(download.Job, progress, download.Cts.Token).ConfigureAwait(false);

            download.ItemResults = result.ItemResults;

            // Before the status: QueueJob only holds back a second job as long as this one has not ended, so the
            // history has to be complete by then. And the last job to end asks for the library scan.
            var finished = await finisher.FinishAsync(download.Job, result, download.SubscriptionId).ConfigureAwait(false);
            lock (_statusLock)
            {
                if (finished.IsComplete)
                {
                    download.Status = DownloadStatus.Finished;
                    download.Progress = 100;
                }
                else if (result.IsCancelled || download.Status == DownloadStatus.Cancelled)
                {
                    download.Status = DownloadStatus.Cancelled;
                }
                else
                {
                    download.Status = DownloadStatus.Failed;
                    download.ErrorMessage = finished.Error ?? result.ErrorMessage ?? "Download fehlgeschlagen (Details siehe unten).";
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
            lock (_statusLock)
            {
                if (download.Status != DownloadStatus.Cancelled)
                {
                    download.Status = DownloadStatus.Failed;
                    download.ErrorMessage = ex.Message;
                }
            }
        }
    }

    private sealed class ScanHolder(DownloadQueueManager queue) : IDisposable
    {
        private int _isDisposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            {
                queue.ReleaseLibraryScan();
            }
        }
    }
}
