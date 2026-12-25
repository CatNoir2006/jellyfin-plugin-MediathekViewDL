using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.History;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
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
    /// <summary>
    /// After how many playlists in a row that cannot be read arte is not asked for subtitles any more.
    /// </summary>
    internal const int MaxSubtitleFailures = 3;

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
    private readonly IDownloadJobFactory _jobFactory;
    private readonly IArteVersionFinder _arteVersionFinder;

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
    /// <param name="jobFactory">The job factory.</param>
    /// <param name="arteVersionFinder">Finds further languages of arte programmes.</param>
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
        IVideoQualitySelector qualitySelector,
        IDownloadJobFactory jobFactory,
        IArteVersionFinder arteVersionFinder)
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
        _jobFactory = jobFactory;
        _arteVersionFinder = arteVersionFinder;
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

        var checks = await CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: false, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        await RememberLibraryAsync(checks.SelectMany(check => check.Existing), subscription).ConfigureAwait(false);
        await RememberReplacedAsync(checks.SelectMany(check => check.Existing), subscription).ConfigureAwait(false);

        var jobs = await CreateJobsAsync(
            checks.ToAsyncEnumerable(),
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
        return CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: true, cancellationToken).SelectMany(check => check.Missing);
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
        return CheckVersionsAsync(subscription, honorHistory: false, keepUnanswered: true, cancellationToken).SelectMany(check => check.Missing);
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
        ArgumentNullException.ThrowIfNull(subscription);

        return _qualitySelector.SelectBestUrlAsync(item, subscription.Download, cancellationToken);
    }

    /// <summary>
    /// Finds everything the subscription wants and checks what of it already exists. Changes nothing.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="honorHistory">Whether to skip items already present in the download history.</param>
    /// <param name="keepUnanswered">Whether to show the entries of arte that a download has to wait with.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The missing and the existing versions of every episode or film.</returns>
    private async IAsyncEnumerable<DuplicateCheck> CheckVersionsAsync(
        Subscription subscription,
        bool honorHistory,
        bool keepUnanswered,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var library = _duplicateFinder.ScanLibrary(subscription);

        // Collected up front: which groups belong together and whether an item is a burned-in duplicate
        // depends on the other results.
        IReadOnlyList<ResultGroupDto> results = await QueryApiAsync(subscription, cancellationToken: cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (subscription.Download.SearchArteLanguages == true)
        {
            results = await _arteVersionFinder.CompleteAsync(results, keepUnanswered, cancellationToken).ConfigureAwait(false);
        }

        var groups = new List<EnrichedGroup>();
        foreach (var group in results)
        {
            groups.AddRange(await _enrichmentService.EnrichAsync(group, subscription.Name, cancellationToken).ConfigureAwait(false));
        }

        foreach (var group in _groupMerger.Merge(LeaveOutBurnedInDuplicates(groups)))
        {
            var plan = DownloadPlanner.Plan(group, subscription);
            foreach (var skipped in plan.Skipped)
            {
                _logger.LogDebug("Skipping '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.", skipped.Entry.Title, skipped.Entry.Id, subscription.Name, skipped.Text);
            }

            var check = await _duplicateFinder.FindAsync(plan, subscription, library, honorHistory).ConfigureAwait(false);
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
    /// Leaves out the versions that only repeat another one with subtitles in the picture. This has to happen before the
    /// groups are merged, so that none of them is named after "Title (mit Untertitel)".
    /// </summary>
    private List<EnrichedGroup> LeaveOutBurnedInDuplicates(List<EnrichedGroup> groups)
    {
        var duplicates = BurnedInSubtitleVariants.FindDuplicates(groups.SelectMany(group => group.Versions).Select(version => version.Entry).ToList());
        foreach (var duplicate in duplicates)
        {
            _logger.LogDebug("Skipping '{Title}' (ID: {Id}): the same version without burned-in subtitles is listed too.", duplicate.Title, duplicate.Id);
        }

        return groups
            .Select(group => group with { Versions = group.Versions.Where(version => !duplicates.Contains(version.Entry)).ToList() })
            .Where(group => group.Versions.Count > 0)
            .ToList();
    }

    /// <summary>
    /// Adds the versions found in the library to the history, so that they are not looked for again.
    /// </summary>
    private async Task RememberLibraryAsync(IEnumerable<ExistingVersion> existing, Subscription subscription)
    {
        foreach (var (version, _, _, path) in existing)
        {
            // A subscription that ignores the history finds the same file on every run.
            if (path is not null && !await _duplicateFinder.IsInHistoryAsync(version.Entry, subscription.Id).ConfigureAwait(false))
            {
                await _downloadHistoryRepository.AddAsync(HistoryEpisodeFactory.OfLibrary(version, path, subscription.Id)).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public Task<List<DownloadJob>> GetJobsForSubscriptionAsync(
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        return CreateJobsAsync(CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: false, cancellationToken), subscription, downloadSubtitles, cancellationToken);
    }

    /// <summary>
    /// Adds entries of MediathekView to the history that arte's versions were put in place of, and whose soundtrack is already
    /// there. The job only knew those that were listed at the time.
    /// </summary>
    private async Task RememberReplacedAsync(IEnumerable<ExistingVersion> existing, Subscription subscription)
    {
        foreach (var version in existing.Where(other => other.IsProcessed).Select(other => other.Version))
        {
            foreach (var replaced in version.Entry.Replaces)
            {
                if (!await _duplicateFinder.IsInHistoryAsync(replaced, subscription.Id).ConfigureAwait(false))
                {
                    await _downloadHistoryRepository.AddAsync(HistoryEpisodeFactory.OfReplaced(version, replaced, subscription.Id)).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task<List<DownloadJob>> CreateJobsAsync(
        IAsyncEnumerable<DuplicateCheck> checks,
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        var settings = JobSettings.ForSubscription(subscription, downloadSubtitles);
        var jobs = new List<DownloadJob>();
        var failures = 0;
        await foreach (var check in checks.ConfigureAwait(false))
        {
            // Every video needs subtitles that go by its name. If only soundtracks are missing, the video is already there and
            // one of them brings the subtitles along.
            var isVideoThere = check.Missing.All(version => version.Plan.FileType == FileType.Audio);
            var needsVideo = false;

            // The main video comes first. If it has no fitting resolution, the next version has to bring the picture.
            foreach (var planned in check.Missing.OrderBy(version => !IsMainVideo(version.Plan)))
            {
                var version = needsVideo && CanBeMainVideo(planned) ? ToMainVideo(planned) : planned;
                var takesSubtitles = version.Plan.FileType != FileType.Audio || (isVideoThere && ReferenceEquals(planned, check.Missing[0]));
                if (downloadSubtitles && takesSubtitles && version.Entry.SubtitlePlaylists.Count > 0)
                {
                    // Each further request could take as long as the timeout.
                    var completed = failures < MaxSubtitleFailures ? await AddSubtitlesAsync(version, check, subscription, cancellationToken).ConfigureAwait(false) : null;
                    if (completed is null)
                    {
                        // Once the video is in the history, nothing would look for them again.
                        failures++;
                        _logger.LogInformation("'{Title}' (ID: {Id}) for subscription '{SubscriptionName}' waits for the next run, because arte's subtitles could not be read.", version.Entry.Title, version.Entry.Id, subscription.Name);
                        continue;
                    }

                    failures = 0;
                    version = completed;
                }

                var job = await CreateJobAsync(version, settings, subscription, cancellationToken).ConfigureAwait(false);
                if (job is not null)
                {
                    jobs.Add(job);
                }

                if (IsMainVideo(version.Plan))
                {
                    needsVideo = job is null;
                }
            }
        }

        return jobs;
    }

    private async Task<DownloadJob?> CreateJobAsync(PlannedVersion version, JobSettings settings, Subscription subscription, CancellationToken cancellationToken)
    {
        var result = await _jobFactory.CreateAsync(version, settings, cancellationToken).ConfigureAwait(false);
        for (var i = 0; result.Job is null && i < version.Alternatives.Count; i++)
        {
            result = await _jobFactory.CreateAsync(version.Alternatives[i], settings, cancellationToken).ConfigureAwait(false);
        }

        if (result.Job is null)
        {
            _logger.LogWarning("Cannot download '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.", version.Entry.Title, version.Entry.Id, subscription.Name, result.Text);
        }

        return result.Job;
    }

    /// <summary>
    /// Adds the subtitles to a version of arte, or returns null if they cannot be read.
    /// </summary>
    private async Task<PlannedVersion?> AddSubtitlesAsync(PlannedVersion version, DuplicateCheck check, Subscription subscription, CancellationToken cancellationToken)
    {
        if (await _arteVersionFinder.AddSubtitlesAsync(version.Entry, GetSubtitleLanguages(check, subscription), cancellationToken).ConfigureAwait(false) is not { } entry)
        {
            return null;
        }

        return version with
        {
            Entry = entry,
            Alternatives = version.Alternatives
                .Select(other => other.Entry.SubtitlePlaylists.SequenceEqual(entry.SubtitlePlaylists) ? other with { Entry = other.Entry with { SubtitleUrls = entry.SubtitleUrls } } : other)
                .ToList(),
        };
    }

    private static bool IsMainVideo(DownloadPlan plan) => plan is { FileType: FileType.Video, IsMainVideo: true };

    private static bool CanBeMainVideo(PlannedVersion version) => ArteEpisodeUrl.GetProgramme(version.Entry.WebsiteUrl) is not null
        && version.Plan is { HasAudiodescription: false, HasClearLanguage: false, HasSignLanguage: false };

    private static PlannedVersion ToMainVideo(PlannedVersion version) => version with
    {
        Plan = version.Plan with { FileType = FileType.Video, IsMainVideo = true },
        Alternatives = version.Alternatives.Select(ToMainVideo).ToList(),
    };

    private static HashSet<string>? GetSubtitleLanguages(DuplicateCheck check, Subscription subscription)
    {
        var soundtracks = check.Missing.Concat(check.Existing.Select(existing => existing.Version)).Select(version => version.Plan.Language);
        return subscription.Download.SubtitleLanguages switch
        {
            SubtitleLanguageSelection.All => null,
            SubtitleLanguageSelection.German => ["deu"],
            _ => ["deu", .. soundtracks],
        };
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
    /// Queries the MediathekView API for results matching the subscription.
    /// </summary>
    /// <param name="subscription">The subscription to query for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The groups retrieved from the API.</returns>
    private async IAsyncEnumerable<ResultGroupDto> QueryApiAsync(Subscription subscription, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var currentPage = 0;
        var hasMoreResults = true;
        var pageSize = Math.Min(_configurationProvider.Configuration.Search.PageSize, ApiQueryDto.MaxSize);
        var maxPages = _configurationProvider.Configuration.Search.MaxPages;

        while (hasMoreResults && currentPage < maxPages)
        {
            var apiQuery = new ApiQueryDto
            {
                Queries = subscription.Search.Criteria,
                Size = pageSize,
                Offset = currentPage * pageSize,
                FillPage = false,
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
