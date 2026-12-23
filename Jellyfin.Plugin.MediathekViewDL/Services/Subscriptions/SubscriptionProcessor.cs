using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Service responsible for searching and filtering content for subscriptions.
/// </summary>
public class SubscriptionProcessor : ISubscriptionProcessor
{
    private readonly ILogger<SubscriptionProcessor> _logger;
    private readonly IMediathekViewApiClient _apiClient;
    private readonly IEnrichmentService _enrichmentService;
    private readonly IGroupMerger _groupMerger;
    private readonly IDuplicateFinder _duplicateFinder;
    private readonly IFileNameBuilderService _fileNameBuilderService;
    private readonly IDownloadHistoryRepository _downloadHistoryRepository;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IDownloadQueueManager _downloadQueueManager;
    private readonly IVideoQualitySelector _qualitySelector;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubscriptionProcessor"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="apiClient">The API client.</param>
    /// <param name="enrichmentService">The enrichment service.</param>
    /// <param name="groupMerger">The group merger.</param>
    /// <param name="duplicateFinder">The duplicate finder.</param>
    /// <param name="fileNameBuilderService">The file name builder service.</param>
    /// <param name="downloadHistoryRepository">The Download History Repo.</param>
    /// <param name="configurationProvider">The Configuration Provider.</param>
    /// <param name="downloadQueueManager">The download queue manager.</param>
    /// <param name="qualitySelector">The video quality selector.</param>
    public SubscriptionProcessor(
        ILogger<SubscriptionProcessor> logger,
        IMediathekViewApiClient apiClient,
        IEnrichmentService enrichmentService,
        IGroupMerger groupMerger,
        IDuplicateFinder duplicateFinder,
        IFileNameBuilderService fileNameBuilderService,
        IDownloadHistoryRepository downloadHistoryRepository,
        IConfigurationProvider configurationProvider,
        IDownloadQueueManager downloadQueueManager,
        IVideoQualitySelector qualitySelector)
    {
        _logger = logger;
        _apiClient = apiClient;
        _enrichmentService = enrichmentService;
        _groupMerger = groupMerger;
        _duplicateFinder = duplicateFinder;
        _fileNameBuilderService = fileNameBuilderService;
        _downloadHistoryRepository = downloadHistoryRepository;
        _configurationProvider = configurationProvider;
        _downloadQueueManager = downloadQueueManager;
        _qualitySelector = qualitySelector;
    }

    /// <inheritdoc/>
    public async Task<int> ProcessSubscriptionAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        // Virtual subscriptions are not downloaded; their items are served through the channel.
        if (subscription.IsVirtual)
        {
            _logger.LogDebug("Skipping download for virtual subscription '{SubscriptionName}'.", subscription.Name);
            return 0;
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return 0;
        }

        var checks = await CheckVersionsAsync(subscription, honorHistory: true, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        await RememberLibraryAsync(checks.SelectMany(check => check.Existing), subscription).ConfigureAwait(false);

        var jobs = await CreateJobsAsync(
            checks.SelectMany(check => check.Missing).ToAsyncEnumerable(),
            subscription,
            config.Download.DownloadSubtitles,
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Found {Count} new items for '{SubscriptionName}'.", jobs.Count, subscription.Name);

        foreach (var job in jobs)
        {
            _downloadQueueManager.QueueJob(job, subscription.Id);
        }

        if (jobs.Count > 0)
        {
            subscription.LastDownloadedTimestamp = DateTime.UtcNow;
        }

        return jobs.Count;
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<PlannedVersion> GetEligibleItemsAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        return CheckVersionsAsync(subscription, honorHistory: true, cancellationToken).SelectMany(check => check.Missing);
    }

    /// <summary>
    /// Returns all items matching the subscription that should be surfaced in the virtual channel.
    /// Unlike <see cref="GetEligibleItemsAsync(Subscription, CancellationToken)"/> this does not filter by download history, so the
    /// channel always reflects the currently available items in the Mediathek.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching items.</returns>
    public IAsyncEnumerable<PlannedVersion> GetChannelItemsAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        return CheckVersionsAsync(subscription, honorHistory: false, cancellationToken).SelectMany(check => check.Missing);
    }

    /// <summary>
    /// Resolves the best streamable video URL for a single API item, honoring the subscription's
    /// quality and fallback settings. Used by the virtual channel to build playable media sources.
    /// </summary>
    /// <param name="subscription">The subscription the item belongs to.</param>
    /// <param name="item">The API result item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The streamable URL, or <c>null</c> if none could be resolved.</returns>
    public Task<string?> GetStreamUrlAsync(Subscription subscription, ResultItemDto item, CancellationToken cancellationToken = default)
    {
        return GetUrlCandidate(item, subscription, cancellationToken);
    }

    /// <summary>
    /// Finds everything the subscription wants and checks what of it already exists. Changes nothing.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="honorHistory">Whether to skip items already present in the download history.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The missing and the existing versions of every episode or film.</returns>
    private async IAsyncEnumerable<DuplicateCheck> CheckVersionsAsync(
        Subscription subscription,
        bool honorHistory,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var library = _duplicateFinder.ScanLibrary(subscription);

        // Collected up front: which groups belong together and whether an item is a burned-in duplicate
        // depends on the other results.
        var groups = new List<EnrichedGroup>();
        await foreach (var group in QueryApiAsync(subscription, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            groups.AddRange(await _enrichmentService.EnrichAsync(group, subscription.Name, cancellationToken).ConfigureAwait(false));
        }

        var burnedInDuplicates = BurnedInSubtitleVariants.FindDuplicates(groups.SelectMany(group => group.Versions).Select(version => version.Entry).ToList());

        foreach (var group in _groupMerger.Merge(groups))
        {
            var plan = DownloadPlanner.Plan(group, subscription);
            foreach (var skipped in plan.Skipped)
            {
                _logger.LogDebug("Skipping '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.", skipped.Entry.Title, skipped.Entry.Id, subscription.Name, skipped.Text);
            }

            var versions = plan.Versions.ToLookup(version => burnedInDuplicates.Contains(version.Entry));
            foreach (var version in versions[true])
            {
                _logger.LogDebug("Skipping '{Title}' (ID: {Id}): the same version without burned-in subtitles is listed too.", version.Entry.Title, version.Entry.Id);
            }

            var check = await _duplicateFinder.FindAsync(plan with { Versions = versions[false].ToList() }, subscription, library, honorHistory).ConfigureAwait(false);
            foreach (var existing in check.Existing)
            {
                var entry = existing.Version.Entry;
                _logger.Log(
                    existing.Reason == ExistenceReason.Library ? LogLevel.Information : LogLevel.Debug,
                    "Skipping '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.",
                    entry.Title,
                    entry.Id,
                    subscription.Name,
                    existing.Text);
            }

            yield return check;
        }
    }

    /// <summary>
    /// Adds the versions found in the library to the history, so that they are not looked for again.
    /// </summary>
    private async Task RememberLibraryAsync(IEnumerable<ExistingVersion> existing, Subscription subscription)
    {
        foreach (var ((entry, plan), _, _, path) in existing)
        {
            // A subscription that ignores the history finds the same file on every run.
            if (path is not null && !await _duplicateFinder.IsInHistoryAsync(entry, subscription.Id).ConfigureAwait(false))
            {
                await _downloadHistoryRepository.AddAsync(string.Empty, entry.Id, subscription.Id, path, entry.Title, plan.Language).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public Task<List<DownloadJob>> GetJobsForSubscriptionAsync(
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        return CreateJobsAsync(GetEligibleItemsAsync(subscription, cancellationToken), subscription, downloadSubtitles, cancellationToken);
    }

    private async Task<List<DownloadJob>> CreateJobsAsync(
        IAsyncEnumerable<PlannedVersion> versions,
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        var jobs = new List<DownloadJob>();

        await foreach (var (item, plan) in versions.ConfigureAwait(false))
        {
            var paths = _fileNameBuilderService.GenerateDownloadPaths(plan, DownloadContext.Subscription);
            if (!paths.IsValid)
            {
                continue;
            }

            string? videoUrl = await GetUrlCandidate(item, subscription, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(videoUrl))
            {
                continue;
            }

            // Subtitle URL for media metadata (only the preferred one). Always stored, even if subtitles are not downloaded,
            // so the subtitle provider can offer them later.
            string? preferredSubtitleUrl = item.GetSubtitle()?.Url;

            // Download Task
            var downloadJob = new DownloadJob
            {
                ItemId = item.Id,
                Title = plan.Title,
                ItemInfo = plan.ToVideoInfo(),
                MediaMetadata = MediaMetadataFactory.Create(item, videoUrl, preferredSubtitleUrl, plan),
            };

            // Video/Main Item
            switch (paths.MainType)
            {
                case FileType.Strm:
                    downloadJob.DownloadItems.Add(new DownloadItem { SourceUrl = videoUrl, DestinationPath = paths.MainFilePath, JobType = DownloadType.StreamingUrl });
                    break;
                case FileType.Video:
                    downloadJob.DownloadItems.Add(new DownloadItem { SourceUrl = videoUrl, DestinationPath = paths.MainFilePath, JobType = DownloadType.FFmpegDownload });

                    break;
                case FileType.Audio:
                    downloadJob.DownloadItems.Add(new DownloadItem { SourceUrl = videoUrl, DestinationPath = paths.MainFilePath, JobType = DownloadType.AudioExtraction });
                    break;
                // Subtitles are downloaded separately.
                case FileType.Subtitle:
                default:
                    _logger.LogError("Unknown file type '{FileType}'.", paths.MainType);
                    break;
            }

            // Subtitle Item
            if (downloadSubtitles)
            {
                foreach (var sub in item.SubtitleUrls)
                {
                    if (sub.Type == SubtitleType.Unknown)
                    {
                        continue;
                    }

                    string subPath = paths.SubtitleFilePath;
                    if (sub.Type == SubtitleType.WEBVTT)
                    {
                        subPath = Path.ChangeExtension(subPath, ".vtt");
                    }

                    downloadJob.DownloadItems.Add(new DownloadItem { SourceUrl = sub.Url, DestinationPath = subPath, JobType = DownloadType.SubtitleDownload });
                }
            }

            if (plan.NfoTitle is not null)
            {
                var seriesName = string.IsNullOrWhiteSpace(plan.SeriesName) ? item.Topic : plan.SeriesName;

                downloadJob.NfoMetadata = new NfoDTO()
                {
                    Title = plan.NfoTitle,
                    Description = item.Description,
                    Show = plan.SeasonNumber.HasValue ? seriesName : string.Empty,
                    Season = plan.SeasonNumber,
                    Episode = plan.EpisodeNumber,
                    Id = item.Id,
                    FilePath = paths.NfoFilePath,
                    Studio = item.Channel,
                    RunTime = item.Duration,
                    AirDate = item.Timestamp.DateTime,
                    Set = string.Empty
                };
            }

            jobs.Add(downloadJob);
        }

        return jobs;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<ResultItemDto> TestSubscriptionAsync(
        Subscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // For dry-run/test, we do not scan the disk for duplicate detection to avoid security risks (CA3003)
        // and because we want to test the query logic primarily.
        // We ensure IgnoreLocalFiles is set for this call.
        var testSub = subscription with { IgnoreLocalFiles = true };

        await foreach (var (item, plan) in GetEligibleItemsAsync(testSub, cancellationToken).ConfigureAwait(false))
        {
            var paths = _fileNameBuilderService.GenerateDownloadPaths(plan, DownloadContext.Subscription);
            string path = paths.MainFilePath;
            if (!paths.IsValid)
            {
                path = "Warnung: Ungültiger Pfad";
            }

            var description = item.Description ?? string.Empty;
            if (description.Length > 100)
            {
                description = string.Concat(description.AsSpan(0, 100), "...");
            }

            yield return item with { Description = $"Pfad: {path} | {description}" };
        }
    }

    /// <summary>
    /// Gets the best available URL candidate for downloading the video.
    /// </summary>
    /// <param name="item">The item to get the url for.</param>
    /// <param name="subscription">The subscription.</param>
    /// <param name="cancellationToken">The cancellationToken.</param>
    /// <returns>The best URL candidate, or null if none found.</returns>
    private async Task<string?> GetUrlCandidate(ResultItemDto item, Subscription subscription, CancellationToken cancellationToken = default)
    {
        var candidates = await _qualitySelector
            .GetOrderedCandidatesAsync(item.VideoUrls, subscription.Download, cancellationToken)
            .ConfigureAwait(false);

        if (candidates.Count == 0)
        {
            _logger.LogWarning("No video URL matches the configured quality settings for item '{Title}'.", item.Title);
            return null;
        }

        return candidates[0].Url;
    }

    /// <summary>
    /// Queries the MediathekView API for results matching the subscription.
    /// </summary>
    /// <param name="subscription">The subscription to query for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The groups retrieved from the API.</returns>
    private async IAsyncEnumerable<ResultGroupDto> QueryApiAsync(Subscription subscription, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var currentPage = 0;
        var hasMoreResults = true;
        var pageSize = _configurationProvider.Configuration.Search.PageSize;
        var maxPages = _configurationProvider.Configuration.Search.MaxPages;

        while (hasMoreResults && currentPage < maxPages)
        {
            var apiQuery = new ApiQueryDto
            {
                Queries = subscription.Search.Criteria,
                Size = pageSize,
                Offset = currentPage * pageSize,
                MinDuration = subscription.Search.MinDurationMinutes * 60,
                MaxDuration = subscription.Search.MaxDurationMinutes * 60,
                MinBroadcastDate = subscription.Search.MinBroadcastDate,
                MaxBroadcastDate = subscription.Search.MaxBroadcastDate,
                Future = _configurationProvider.Configuration.Search.SearchInFutureBroadcasts,
            };

            QueryResultDto result;
            try
            {
                result = await _apiClient.SearchAsync(apiQuery, cancellationToken).ConfigureAwait(false);
            }
            catch (MediathekException ex)
            {
                _logger.LogWarning(ex, "Could not retrieve search results for subscription '{SubscriptionName}' due to an API error.", subscription.Name);
                yield break;
            }

            if (result.QueryInfo.TotalResults > (currentPage + 1) * pageSize)
            {
                hasMoreResults = true;
                currentPage++;
            }
            else
            {
                hasMoreResults = false;
            }

            foreach (var group in result.Groups)
            {
                yield return group;
            }
        }
    }
}
