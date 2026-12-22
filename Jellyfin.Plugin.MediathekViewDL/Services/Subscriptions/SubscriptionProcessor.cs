using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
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
    private readonly ILocalMediaScanner _localMediaScanner;
    private readonly IFileNameBuilderService _fileNameBuilderService;
    private readonly IFFmpegService _ffmpegService;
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
    /// <param name="localMediaScanner">The local media scanner.</param>
    /// <param name="fileNameBuilderService">The file name builder service.</param>
    /// <param name="ffmpegService">The ffmpeg Service.</param>
    /// <param name="downloadHistoryRepository">The Download History Repo.</param>
    /// <param name="configurationProvider">The Configuration Provider.</param>
    /// <param name="downloadQueueManager">The download queue manager.</param>
    /// <param name="qualitySelector">The video quality selector.</param>
    public SubscriptionProcessor(
        ILogger<SubscriptionProcessor> logger,
        IMediathekViewApiClient apiClient,
        IEnrichmentService enrichmentService,
        IGroupMerger groupMerger,
        ILocalMediaScanner localMediaScanner,
        IFileNameBuilderService fileNameBuilderService,
        IFFmpegService ffmpegService,
        IDownloadHistoryRepository downloadHistoryRepository,
        IConfigurationProvider configurationProvider,
        IDownloadQueueManager downloadQueueManager,
        IVideoQualitySelector qualitySelector)
    {
        _logger = logger;
        _apiClient = apiClient;
        _enrichmentService = enrichmentService;
        _groupMerger = groupMerger;
        _localMediaScanner = localMediaScanner;
        _fileNameBuilderService = fileNameBuilderService;
        _ffmpegService = ffmpegService;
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

        var jobs = await GetJobsForSubscriptionAsync(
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
    public async IAsyncEnumerable<(ResultItemDto Item, VideoInfo VideoInfo)> GetEligibleItemsAsync(
        Subscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in GetEligibleItemsAsync(subscription, honorHistory: true, cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
    }

    /// <summary>
    /// Returns all items matching the subscription that should be surfaced in the virtual channel.
    /// Unlike <see cref="GetEligibleItemsAsync(Subscription, CancellationToken)"/> this does not filter by download history, so the
    /// channel always reflects the currently available items in the Mediathek.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching items.</returns>
    public async IAsyncEnumerable<(ResultItemDto Item, VideoInfo VideoInfo)> GetChannelItemsAsync(
        Subscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in GetEligibleItemsAsync(subscription, honorHistory: false, cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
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
    /// Returns all items matching the subscription, optionally filtering out items that were
    /// already processed according to the download history.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="honorHistory">Whether to skip items already present in the download history.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching items.</returns>
    private async IAsyncEnumerable<(ResultItemDto Item, VideoInfo VideoInfo)> GetEligibleItemsAsync(
        Subscription subscription,
        bool honorHistory,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        LocalEpisodeCache? localEpisodeCache = null;
        if (subscription.Download.EnhancedDuplicateDetection && !subscription.IgnoreLocalFiles)
        {
            var subscriptionBaseDir = _fileNameBuilderService.GetSubscriptionBaseDirectory(subscription, DownloadContext.Subscription);
            if (!string.IsNullOrWhiteSpace(subscriptionBaseDir))
            {
                localEpisodeCache = _localMediaScanner.ScanDirectory(subscriptionBaseDir, subscription.Name);
            }
        }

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
            // Every version is still processed on its own (#241).
            foreach (var item in group.Versions.Select(version => version.Entry))
            {
                if (burnedInDuplicates.Contains(item))
                {
                    _logger.LogDebug("Skipping '{Title}' (ID: {Id}): the same version without burned-in subtitles is listed too.", item.Title, item.Id);
                    continue;
                }

                if (honorHistory && !subscription.IgnoreHistory && await IsInDownloadCache(item, subscription.Id).ConfigureAwait(false))
                {
                    _logger.LogDebug("Skipping item '{Title}' (ID: {Id}) as it was already processed for subscription '{SubscriptionName}'.", item.Title, item.Id, subscription.Name);
                    continue;
                }

                var tempVideoInfo = CreateVideoInfo(group, item, subscription);

                if (!await MatchesSubCriteriaAsync(tempVideoInfo, subscription, item, localEpisodeCache).ConfigureAwait(false))
                {
                    continue;
                }

                yield return (item, tempVideoInfo!);
            }
        }
    }

    /// <summary>
    /// Describes a version the way the subscription wants it: its name for the series, its rules for the title
    /// and the language.
    /// </summary>
    /// <param name="group">The group with everything that is known about it.</param>
    /// <param name="item">The version.</param>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The video info, or null if not even a title is known.</returns>
    private static VideoInfo? CreateVideoInfo(EnrichedGroup group, ResultItemDto item, Subscription subscription)
    {
        var videoInfo = group.ToVideoInfo(item);
        if (videoInfo is null)
        {
            return null;
        }

        videoInfo.Topic = subscription.Name;
        if (subscription.Metadata.KeepOriginalTitle)
        {
            videoInfo.Title = item.Title;
        }

        SetOvLanguageIfSet(subscription, videoInfo);

        if (subscription.Metadata.AppendDateToTitle || subscription.Metadata.AppendTimeToTitle)
        {
            var suffixParts = new List<string>();

            // MediathekView's timestamps are UTC: the viewer knows the programme by its German
            // time (20:15, not 18-15 in summer), and just after midnight by its German date.
            var airTime = BroadcastTime.ToGermanTime(item.Timestamp);

            if (subscription.Metadata.AppendDateToTitle)
            {
                var dateStr = airTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!videoInfo.Title.Contains(dateStr, StringComparison.OrdinalIgnoreCase))
                {
                    suffixParts.Add(dateStr);
                }
            }

            if (subscription.Metadata.AppendTimeToTitle)
            {
                // using HH-mm because : is invalid in filenames
                var timeStr = airTime.ToString("HH-mm", CultureInfo.InvariantCulture);
                if (!videoInfo.Title.Contains(timeStr, StringComparison.OrdinalIgnoreCase))
                {
                    suffixParts.Add(timeStr);
                }
            }

            if (suffixParts.Count > 0)
            {
                videoInfo.Title = $"{videoInfo.Title} - {string.Join(" ", suffixParts)}";
            }

            // A date makes "Tagesschau" an episode, but not a trailer or an interview. An interview with
            // an episode number already is one.
            videoInfo.IsShow |= videoInfo is { IsTrailer: false, IsInterview: false };
        }

        return videoInfo;
    }

    /// <inheritdoc/>
    public async Task<List<DownloadJob>> GetJobsForSubscriptionAsync(
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        var jobs = new List<DownloadJob>();

        await foreach (var (item, tempVideoInfo) in GetEligibleItemsAsync(subscription, cancellationToken).ConfigureAwait(false))
        {
            var paths = _fileNameBuilderService.GenerateDownloadPaths(tempVideoInfo, subscription, DownloadContext.Subscription);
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
                Title = tempVideoInfo.Title,
                ItemInfo = tempVideoInfo,
                MediaMetadata = MediaMetadataFactory.Create(item, videoUrl, preferredSubtitleUrl, tempVideoInfo),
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

            if (subscription.Metadata.CreateNfo)
            {
                var topic = string.IsNullOrWhiteSpace(subscription.Name) ? item.Topic : subscription.Name;

                downloadJob.NfoMetadata = new NfoDTO()
                {
                    // "Aus dem Titel entfernen" applies to the NFO title only - the episode title
                    // Jellyfin shows. The file name keeps the title as the broadcaster sent it.
                    Title = subscription.Metadata.KeepOriginalTitle
                        ? tempVideoInfo.Title
                        : TitleCleanup.RemoveParts(tempVideoInfo.Title, subscription.Metadata.TitleRemovals),
                    Description = item.Description,
                    Show = tempVideoInfo.SeasonNumber.HasValue ? topic : string.Empty,
                    Season = tempVideoInfo.SeasonNumber,
                    Episode = tempVideoInfo.EpisodeNumber,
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

        await foreach (var (item, tempVideoInfo) in GetEligibleItemsAsync(testSub, cancellationToken).ConfigureAwait(false))
        {
            var paths = _fileNameBuilderService.GenerateDownloadPaths(tempVideoInfo, testSub, DownloadContext.Subscription);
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
    /// Tells whether an item was broadcast on one of the selected weekdays, German local time.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="weekdays">The selected weekdays; null or empty means every day.</param>
    /// <returns>True when the item passes.</returns>
    internal static bool IsOnSelectedWeekday(ResultItemDto item, IReadOnlyCollection<DayOfWeek>? weekdays)
    {
        return weekdays is not { Count: > 0 }
            || weekdays.Contains(BroadcastTime.ToGermanTime(item.Timestamp).DayOfWeek);
    }

    /// <summary>
    /// Applies filtering rules to determine if the item should be processed.
    /// </summary>
    /// <returns>True if the item passes all filters; otherwise, false.</returns>
    private async Task<bool> MatchesSubCriteriaAsync([NotNullWhen(true)] VideoInfo? tempVideoInfo, Subscription subscription, ResultItemDto item, LocalEpisodeCache? localEpisodeCache)
    {
        if (tempVideoInfo == null)
        {
            _logger.LogDebug("Skipping item '{Title}' due to video info parsing failure.", item.Title);
            return false;
        }

        if (!IsOnSelectedWeekday(item, subscription.Search.BroadcastWeekdays))
        {
            _logger.LogDebug("Skipping item '{Title}': it was not broadcast on one of the selected weekdays.", item.Title);
            return false;
        }

        if (localEpisodeCache != null && localEpisodeCache.Contains(tempVideoInfo))
        {
            _logger.LogInformation(
                "Skipping item '{Title}' (S{Season}E{Episode} / Abs: {Abs}) as it was found locally via enhanced duplicate detection.",
                item.Title,
                tempVideoInfo.SeasonNumber,
                tempVideoInfo.EpisodeNumber,
                tempVideoInfo.AbsoluteEpisodeNumber);

            var localPath = localEpisodeCache.GetExistingFilePath(tempVideoInfo);
            await _downloadHistoryRepository.AddAsync(string.Empty, item.Id, subscription.Id, localPath!, item.Title, tempVideoInfo.Language).ConfigureAwait(false);
            return false;
        }

        if (!subscription.Accessibility.AllowAudioDescription && tempVideoInfo.HasAudiodescription)
        {
            _logger.LogDebug("Skipping item '{Title}' due to Audiodescription and subscription preference.", item.Title);
            return false;
        }

        if (!subscription.Accessibility.AllowSignLanguage && tempVideoInfo.HasSignLanguage)
        {
            _logger.LogDebug("Skipping item '{Title}' due to Sign Language and subscription preference.", item.Title);
            return false;
        }

        if (!subscription.Accessibility.AllowClearLanguage && tempVideoInfo.HasClearLanguage)
        {
            _logger.LogDebug("Skipping item '{Title}' due to plain language (klare Sprache) and subscription preference.", item.Title);
            return false;
        }

        if (!AudioLanguageList.Allows(subscription.Download.SelectedAudioLanguages, tempVideoInfo.Language))
        {
            _logger.LogDebug("Skipping item '{Title}': its language '{Language}' is not one the subscription keeps.", item.Title, tempVideoInfo.Language);
            return false;
        }

        if (subscription.Series.EnforceSeriesParsing && !tempVideoInfo.IsShow && !subscription.Series.TreatNonEpisodesAsExtras)
        {
            _logger.LogDebug("Skipping item '{Title}' due to EnforceSeriesParsing and parsing result.", item.Title);
            return false;
        }

        if ((subscription.Series.EnforceSeriesParsing && !subscription.Series.AllowAbsoluteEpisodeNumbering && !tempVideoInfo.HasSeasonEpisodeNumbering) && (!subscription.Series.TreatNonEpisodesAsExtras && !tempVideoInfo.IsShow))
        {
            _logger.LogDebug("Skipping item '{Title}' due to absolute episode numbering and subscription preference.", item.Title);
            return false;
        }

        if (subscription.Series.TreatNonEpisodesAsExtras)
        {
            if (tempVideoInfo.IsTrailer && !subscription.Series.SaveTrailers)
            {
                _logger.LogDebug("Skipping item '{Title}' because it is a trailer and SaveTrailers is disabled.", item.Title);
                return false;
            }

            // "Das Interview (S01/E05)" is an episode by that name. Any other number belongs to something
            // else: "Interview zu Folge 448", "Interview mit Fred Zinnemann (1961)".
            if (tempVideoInfo is { IsInterview: true, HasSeasonEpisodeNumbering: false } && !subscription.Series.SaveInterviews)
            {
                _logger.LogDebug("Skipping item '{Title}' because it is an interview and SaveInterviews is disabled.", item.Title);
                return false;
            }

            if (tempVideoInfo is { IsTrailer: false, IsInterview: false, IsShow: false } && !subscription.Series.SaveGenericExtras)
            {
                _logger.LogDebug("Skipping item '{Title}' because it is a generic extra and SaveGenericExtras is disabled.", item.Title);
                return false;
            }
        }

        return true;
    }

    private async Task<bool> IsInDownloadCache(ResultItemDto item, Guid subscriptionId)
    {
        // Primary check by the (possibly unstable) API item ID.
        if (await _downloadHistoryRepository.ExistsByItemIdAndSubscriptionIdAsync(item.Id, subscriptionId).ConfigureAwait(false))
        {
            return true;
        }

        // Secondary, more robust check by video URL. The API item ID can change when an entry is
        // re-published or de-duplicated, but the actual video URL stays the same. This prevents
        // extras and one-off (non-series) items from being downloaded again and again.
        var urls = item.VideoUrls.Select(v => v.Url).Where(u => !string.IsNullOrWhiteSpace(u));
        return await _downloadHistoryRepository.ExistsByAnyUrlAndSubscriptionIdAsync(urls, subscriptionId).ConfigureAwait(false);
    }

    private static void SetOvLanguageIfSet(Subscription subscription, VideoInfo videoInfo)
    {
        if (videoInfo.Language == "und" && !string.IsNullOrWhiteSpace(subscription.Metadata.OriginalLanguage))
        {
            // "en" is accepted, too, but the plugin writes and compares "eng".
            videoInfo.Language = AudioLanguageList.Normalize(subscription.Metadata.OriginalLanguage);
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
