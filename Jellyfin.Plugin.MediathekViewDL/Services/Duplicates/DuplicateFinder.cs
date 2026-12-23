using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <inheritdoc />
public class DuplicateFinder : IDuplicateFinder
{
    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly ILocalMediaScanner _localMediaScanner;
    private readonly IFileNameBuilderService _fileNameBuilderService;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateFinder"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="localMediaScanner">The local media scanner.</param>
    /// <param name="fileNameBuilderService">The file name builder service.</param>
    public DuplicateFinder(IDownloadHistoryRepository historyRepository, ILocalMediaScanner localMediaScanner, IFileNameBuilderService fileNameBuilderService)
    {
        _historyRepository = historyRepository;
        _localMediaScanner = localMediaScanner;
        _fileNameBuilderService = fileNameBuilderService;
    }

    /// <inheritdoc />
    public LocalEpisodeCache? ScanLibrary(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        if (!subscription.Download.EnhancedDuplicateDetection || subscription.IgnoreLocalFiles)
        {
            return null;
        }

        var directory = _fileNameBuilderService.GetSubscriptionBaseDirectory(subscription, DownloadContext.Subscription);
        return string.IsNullOrWhiteSpace(directory) ? null : _localMediaScanner.ScanDirectory(directory, subscription.Name);
    }

    /// <inheritdoc />
    public async Task<DuplicateCheck> FindAsync(GroupPlan plan, Subscription subscription, LocalEpisodeCache? library, bool honorHistory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(subscription);

        var missing = new List<PlannedVersion>();
        var existing = new List<ExistingVersion>();
        foreach (var version in plan.Versions)
        {
            if (honorHistory && !subscription.IgnoreHistory && await IsInHistoryAsync(version.Entry, subscription.Id).ConfigureAwait(false))
            {
                existing.Add(new ExistingVersion(version, ExistenceReason.History, "it was already processed"));
            }
            else if (library?.GetExistingFilePath(version.Plan.ToVideoInfo()) is { } path)
            {
                existing.Add(new ExistingVersion(version, ExistenceReason.Library, $"it is in the library: {path}", path));
            }
            else
            {
                missing.Add(version);
            }
        }

        return new DuplicateCheck(plan.Key, missing, existing);
    }

    /// <inheritdoc />
    public async Task<bool> IsInHistoryAsync(ResultItemDto entry, Guid subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Primary check by the (possibly unstable) API item ID.
        if (await _historyRepository.ExistsByItemIdAndSubscriptionIdAsync(entry.Id, subscriptionId).ConfigureAwait(false))
        {
            return true;
        }

        // Secondary, more robust check by video URL. The API item ID can change when an entry is
        // re-published or de-duplicated, but the actual video URL stays the same. This prevents
        // extras and one-off (non-series) items from being downloaded again and again.
        var urls = entry.VideoUrls.Select(v => v.Url).Where(u => !string.IsNullOrWhiteSpace(u));
        return await _historyRepository.ExistsByAnyUrlAndSubscriptionIdAsync(urls, subscriptionId).ConfigureAwait(false);
    }
}
