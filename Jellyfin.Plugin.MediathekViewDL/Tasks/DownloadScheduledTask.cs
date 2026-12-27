using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Tasks;

/// <summary>
/// Scheduled task to process download subscriptions.
/// </summary>
public class DownloadScheduledTask : IScheduledTask
{
    private readonly ILogger<DownloadScheduledTask> _logger;
    private readonly ISubscriptionRunner _subscriptionRunner;
    private readonly IConfigurationProvider _configurationProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadScheduledTask"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="subscriptionRunner">Runs the subscriptions.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    public DownloadScheduledTask(
        ILogger<DownloadScheduledTask> logger,
        ISubscriptionRunner subscriptionRunner,
        IConfigurationProvider configurationProvider)
    {
        _logger = logger;
        _subscriptionRunner = subscriptionRunner;
        _configurationProvider = configurationProvider;
    }

    /// <inheritdoc />
    public string Name => "Mediathek Abo-Downloader";

    /// <inheritdoc />
    public string Key => Constants.GetSchedTaskKey("MediathekAboDownloader");

    /// <inheritdoc />
    public string Category => "Mediathek Downloader";

    /// <inheritdoc />
    public string Description => "Sucht nach neuen Inhalten für Abonnements und fügt sie der Download-Warteschlange hinzu.";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // Run every 6 hours
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(6).Ticks };
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            _logger.LogError("Mediathek subscription download task aborted because the plugin failed to initialize: {ErrorMessage}", Plugin.Instance.InitializationException.Message);
            return;
        }

        _logger.LogInformation("Starting Mediathek subscription download task.");
        progress.Report(0);

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null || config.Subscriptions.Count == 0)
        {
            _logger.LogInformation("No subscriptions configured. Task finished.");
            return;
        }

        var newLastRun = DateTime.UtcNow;
        var failures = new List<(string Name, Exception Error)>();
        var downloads = new Dictionary<Guid, Subscription>();
        var subscriptions = config.Subscriptions.ToList();
        var subscriptionProgressShare = subscriptions.Count > 0 ? 100.0 / subscriptions.Count : 0;

        for (int i = 0; i < subscriptions.Count; i++)
        {
            // The one of now: the others before it can take many minutes, and the user can have changed or deleted it meanwhile.
            var id = subscriptions[i].Id;
            var subscription = _configurationProvider.ConfigurationOrNull?.Subscriptions.ToList().Find(current => current.Id == id);

            // Virtual ones are not downloaded, their items are served through the channel.
            if (subscription is not { IsEnabled: true, IsVirtual: false })
            {
                _logger.LogDebug("Skipping disabled, virtual or deleted subscription '{SubscriptionName}'.", subscriptions[i].Name);
                progress.Report((double)(i + 1) * subscriptionProgressShare);
                continue;
            }

            var baseProgressForSubscription = (double)i * subscriptionProgressShare;
            progress.Report(baseProgressForSubscription);

            // The others must not wait until this one is repaired.
            var lastDownload = subscription.LastDownloadedTimestamp;
            var run = await _subscriptionRunner.RunAsync(subscription, new RunProgress(progress, baseProgressForSubscription, subscriptionProgressShare), cancellationToken).ConfigureAwait(false);
            if (run.Error is not null)
            {
                failures.Add((subscription.Name, run.Error));
            }

            if (subscription.LastDownloadedTimestamp != lastDownload)
            {
                downloads[subscription.Id] = subscription;
            }

            progress.Report(baseProgressForSubscription + subscriptionProgressShare);
        }

        SaveTimestamps(newLastRun, downloads);

        if (failures.Count > 0)
        {
            // Jellyfin shows the task as failed, with this message.
            throw new AggregateException($"Fehler bei diesen Abos: {string.Join(", ", failures.Select(failure => failure.Name))}.", failures.Select(failure => failure.Error));
        }

        progress.Report(100);
        _logger.LogInformation("Mediathek subscription discovery task finished. Jobs are in the download queue.");
    }

    /// <summary>
    /// Saves when the run started and which subscriptions found something new.
    /// </summary>
    /// <remarks>
    /// A run takes minutes. Saving the settings meanwhile replaces the whole configuration, so the one the run
    /// started with is out of date by now: only the timestamps may be taken from it.
    /// </remarks>
    private void SaveTimestamps(DateTime lastRun, Dictionary<Guid, Subscription> downloads)
    {
        var current = _configurationProvider.ConfigurationOrNull;
        if (current is null)
        {
            return;
        }

        foreach (var subscription in current.Subscriptions.ToList())
        {
            // A newer time is from a run the user started by hand.
            if (downloads.TryGetValue(subscription.Id, out var processed) && processed.LastDownloadedTimestamp is { } time && !(subscription.LastDownloadedTimestamp > time))
            {
                subscription.LastDownloadedTimestamp = time;
            }
        }

        current.LastRun = lastRun;
        _configurationProvider.TryUpdate(current);
    }

    // Not Progress<T>: that one reports later, on another thread, and the progress would jump back.
    private sealed class RunProgress(IProgress<double> task, double start, double share) : IProgress<double>
    {
        public void Report(double value) => task.Report(start + (share * value / 100));
    }
}
