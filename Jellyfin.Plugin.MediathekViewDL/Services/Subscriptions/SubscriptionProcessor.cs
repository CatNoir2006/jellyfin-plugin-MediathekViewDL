using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.History;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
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
    private readonly IReadOnlyList<IVersionFinder> _versionFinders;
    private readonly IKnownVideoFinder _knownVideoFinder;
    private readonly ISameTitleResolver _sameTitleResolver;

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
    /// <param name="arteVersionFinder">Reads the subtitles of arte.</param>
    /// <param name="versionFinders">Ask the broadcasters for the versions of their programmes.</param>
    /// <param name="knownVideoFinder">Finds a video that was saved under another name.</param>
    /// <param name="sameTitleResolver">Keeps programmes with the same title apart.</param>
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
        IArteVersionFinder arteVersionFinder,
        IEnumerable<IVersionFinder> versionFinders,
        IKnownVideoFinder knownVideoFinder,
        ISameTitleResolver sameTitleResolver)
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
        _versionFinders = versionFinders.ToList();
        _knownVideoFinder = knownVideoFinder;
        _sameTitleResolver = sameTitleResolver;
    }

    /// <summary>
    /// Gets or sets how long the virtual channel waits for arte. Somebody is waiting for the list, and with many programmes it
    /// would take a minute. The others are shown as MediathekView lists them, until the list is loaded again.
    /// </summary>
    internal TimeSpan ChannelPatience { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets how long a test waits for the broadcasters. The browser gets no answer until then, and a proxy in between often gives up after a minute.
    /// </summary>
    internal TimeSpan TestPatience { get; init; } = TimeSpan.FromSeconds(40);

    /// <inheritdoc/>
    public async Task<int> ProcessSubscriptionAsync(Subscription subscription, SubscriptionRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        // Virtual subscriptions are not downloaded; their items are served through the channel.
        if (subscription.IsVirtual)
        {
            _logger.LogDebug("Skipping download for virtual subscription '{SubscriptionName}'.", subscription.Name);
            run.Warn("Ein virtuelles Abo lädt nichts herunter, seine Sendungen stehen im Kanal.");
            return 0;
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return 0;
        }

        // Each one is queued as soon as it is known, looking into the videos can take minutes.
        // The library is scanned once at the end, not after every download that is faster than the run.
        using var scanLater = _downloadQueueManager.HoldLibraryScan();
        var count = 0;
        var checks = RememberAsync(CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: false, run, cancellationToken), subscription);
        await foreach (var (job, version) in CreateJobsAsync(checks, subscription, config.Download.DownloadSubtitles, run, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = _downloadQueueManager.QueueJob(job, subscription.Id);
            var (outcome, text) = result switch
            {
                QueueResult.AlreadyQueued => (RunOutcome.Existing, RunTexts.Loading),
                QueueResult.QueuedAsFallback => (RunOutcome.Existing, RunTexts.IsFallback),
                QueueResult.NameTaken => (RunOutcome.Waiting, RunTexts.NameTaken),
                _ => (RunOutcome.New, Path.GetFileName(job.DownloadItems.First().DestinationPath)),
            };
            run.Note(outcome, version.Entry, text, version.Plan);
            if (result == QueueResult.Queued)
            {
                subscription.LastDownloadedTimestamp = DateTime.UtcNow;
                count++;
            }
        }

        _logger.LogInformation("Found {Count} new items for '{SubscriptionName}'.", count, subscription.Name);
        return count;
    }

    /// <summary>
    /// Notes in the history what already exists.
    /// </summary>
    private async IAsyncEnumerable<DuplicateCheck> RememberAsync(IAsyncEnumerable<DuplicateCheck> checks, Subscription subscription)
    {
        await foreach (var check in checks.ConfigureAwait(false))
        {
            await RememberLibraryAsync(check.Existing, subscription).ConfigureAwait(false);
            await RememberReplacedAsync(check.Existing, subscription).ConfigureAwait(false);
            yield return check;
        }
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<PlannedVersion> GetEligibleItemsAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        return CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: true, new SubscriptionRun(subscription.Id, subscription.Name), cancellationToken).SelectMany(check => check.Missing);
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
        return CheckVersionsAsync(subscription, honorHistory: false, keepUnanswered: true, new SubscriptionRun(subscription.Id, subscription.Name), cancellationToken, ChannelPatience).SelectMany(check => check.Missing);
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
    /// <param name="run">Gets the progress and every decision.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="patience">How long to ask arte at most, null for as long as it takes.</param>
    /// <returns>The missing and the existing versions of every episode or film.</returns>
    private async IAsyncEnumerable<DuplicateCheck> CheckVersionsAsync(
        Subscription subscription,
        bool honorHistory,
        bool keepUnanswered,
        SubscriptionRun run,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        TimeSpan? patience = null)
    {
        var library = _duplicateFinder.ScanLibrary(subscription);

        // Collected up front: which groups belong together and whether an item is a burned-in duplicate
        // depends on the other results.
        IReadOnlyList<ResultGroupDto> results = await QueryApiAsync(subscription, run, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        var listed = results;
        run.Report(RunStage.Asking, 0, 1);

        // Asking the broadcasters takes much longer than what comes after it. One without any entry must not cost the others their time.
        var pages = results.SelectMany(group => group.Versions).Select(entry => entry.WebsiteUrl).ToList();
        var finders = _versionFinders.Where(finder => finder.IsWanted(subscription.Download) && pages.Exists(page => finder.GetProgramme(page) is not null)).ToList();
        var (step, steps) = (9 * finders.Count, Math.Max(1, 10 * finders.Count));
        var restricted = new Dictionary<string, (string Broadcaster, string Programme, int Age)>();
        for (var i = 0; i < finders.Count; i++)
        {
            var (finder, before) = (finders[i], i);
            var completed = await finder.CompleteAsync(results, keepUnanswered, cancellationToken, (done, total) => run.Report(RunStage.Asking, 9 * ((before * total) + done), steps * total), patience / finders.Count).ConfigureAwait(false);
            await NoteReplacedAsync(results, completed, finder, subscription, run).ConfigureAwait(false);
            results = completed;
            if (!keepUnanswered && !subscription.Download.DownloadAgeRestrictedByDay)
            {
                foreach (var page in results.SelectMany(group => group.Versions).Select(entry => entry.WebsiteUrl).OfType<string>())
                {
                    if (finder.GetProgramme(page) is { } programme && finder.GetAgeRestriction(programme) is { } age)
                    {
                        restricted[page] = (finder.Broadcaster, programme, age);
                    }
                }
            }
        }

        var groups = new List<EnrichedGroup>();
        for (var i = 0; i < results.Count; i++)
        {
            groups.AddRange(await _enrichmentService.EnrichAsync(results[i], subscription.Name, cancellationToken).ConfigureAwait(false));
            run.Report(RunStage.Asking, (step * results.Count) + i + 1, steps * results.Count);
        }

        // Before anything is left out, so that the user finds it at its episode.
        foreach (var group in groups)
        {
            run.AddEpisode(GetKey(group), group.Versions.Select(version => version.Entry));
        }

        var episodes = _groupMerger.Merge(LeaveOutBurnedInDuplicates(keepUnanswered ? groups : await LeaveOutUnansweredAsync(groups, subscription, run).ConfigureAwait(false), run));
        // Also in what has to wait for its broadcaster: the German version is there, it only comes later. But an entry whose broadcaster
        // named other versions only looked like German.
        var answered = finders.SelectMany(finder => results.SelectMany(group => group.Versions).Select(entry => (finder, finder.GetProgramme(entry.WebsiteUrl)))).ToHashSet();
        var waiting = listed.SelectMany(group => group.Versions)
            .Where(entry => ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) is null
                && finders.Exists(finder => finder.GetProgramme(entry.WebsiteUrl) is { } programme && !answered.Contains((finder, programme))));
        var others = new List<EnrichedGroup>();
        foreach (var entry in waiting)
        {
            others.AddRange(await _enrichmentService.EnrichAsync(ResultGroupDto.FromSingleVersion(entry), subscription.Name, cancellationToken).ConfigureAwait(false));
        }

        var hasGerman = DownloadPlanner.FindGerman(episodes.Concat(others));
        var hidden = new HashSet<(string Broadcaster, string Programme, int Age)>();
        for (var i = 0; i < episodes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            run.Report(RunStage.Checking, i, episodes.Count);
            var group = episodes[i];
            var plan = DownloadPlanner.Plan(group, subscription, hasGerman);
            foreach (var skipped in plan.Skipped)
            {
                _logger.LogDebug("Skipping '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.", skipped.Entry.Title, skipped.Entry.Id, subscription.Name, skipped.Text);
                run.Note(RunOutcome.Skipped, skipped.Entry, RunTexts.Of(skipped));
            }

            var check = await _duplicateFinder.FindAsync(plan, subscription, library, honorHistory, cancellationToken).ConfigureAwait(false);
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
                run.Note(RunTexts.GetOutcome(existing.Reason), entry, RunTexts.Of(existing), existing.Version.Plan);
            }

            if (check.Missing.Count > 0 && group.Versions.Select(version => version.Entry.WebsiteUrl).FirstOrDefault(page => page is not null && restricted.ContainsKey(page)) is { } restrictedPage)
            {
                // Only at night it is known which languages there are, and what comes by day is in the history for good.
                hidden.Add(restricted[restrictedPage]);
                foreach (var version in check.Missing)
                {
                    run.Note(RunOutcome.Waiting, version.Entry, RunTexts.GetAgeRestricted(restricted[restrictedPage].Broadcaster, restricted[restrictedPage].Age));
                }

                check = check with { Missing = [] };
            }

            yield return check;
        }

        // The versions of a programme can be in several groups.
        foreach (var programmes in hidden.GroupBy(programme => programme.Broadcaster, programme => programme.Age))
        {
            _logger.LogWarning("Skipping {Count} programmes for subscription '{SubscriptionName}': {Broadcaster} does not show them by day, so the scheduled task has to run at night.", programmes.Count(), subscription.Name, programmes.Key);
            run.Warn(RunTexts.GetAgeHint(programmes.Key, programmes.ToList()));
        }
    }

    /// <summary>
    /// Gets what all entries of an episode or film have in common. MediathekView does not always say that the audio description
    /// belongs to it, but it has the same title and number, and was broadcast at the same time.
    /// </summary>
    private static string GetKey(EnrichedGroup group)
    {
        if (group.ArteProgramme is { } programme)
        {
            return programme;
        }

        var (key, episode, first) = (group.Key, group.Episode, group.Versions[0].Entry);
        var common = key.Origin == GroupKeyOrigin.Derived
            ? string.Create(CultureInfo.InvariantCulture, $"{first.Channel} {first.Timestamp.ToUnixTimeSeconds()} {episode.SeasonNumber?.Value}/{episode.EpisodeNumber?.Value}/{episode.AbsoluteEpisodeNumber?.Value} {episode.Title?.Value ?? first.Title}")
            : key.Value;
        return string.Create(CultureInfo.InvariantCulture, $"{key.Role.Kind}{key.Role.PartNumber} {common}");
    }

    /// <summary>
    /// Leaves out the programmes whose languages are not known yet. Which version brings the picture depends on all of them.
    /// </summary>
    private async Task<List<EnrichedGroup>> LeaveOutUnansweredAsync(List<EnrichedGroup> groups, Subscription subscription, SubscriptionRun run)
    {
        var waiting = groups
            .Where(group => group.Versions.Any(version => version.Facts.CanBeAskedAgain?.Value == true))
            .Select(group => group.ArteProgramme)
            .ToHashSet();
        var kept = new List<EnrichedGroup>();
        foreach (var group in groups)
        {
            // An entry whose video is gone must not take the place of one that can be downloaded.
            var isWaiting = group.ArteProgramme is not null && waiting.Contains(group.ArteProgramme);
            var versions = group.Versions.Where(version => !isWaiting && version.Facts.CanBeAskedAgain is null).ToList();
            foreach (var version in group.Versions.Except(versions))
            {
                // What was downloaded before needs no answer any more.
                var (outcome, text) = !subscription.IgnoreHistory && await _duplicateFinder.IsInHistoryAsync(version.Entry, subscription.Id).ConfigureAwait(false) ? (RunOutcome.Existing, RunTexts.InHistory)
                    : isWaiting ? (RunOutcome.Waiting, RunTexts.GetNoAnswer(_arteVersionFinder.Broadcaster))
                    : (RunOutcome.Skipped, RunTexts.NotAtArte);
                run.Note(outcome, version.Entry, text);
            }

            if (versions.Count > 0)
            {
                kept.Add(group with { Versions = versions });
            }
        }

        return kept;
    }

    /// <summary>
    /// Leaves out the versions that only repeat another one with subtitles in the picture. This has to happen before the
    /// groups are merged, so that none of them is named after "Title (mit Untertitel)".
    /// </summary>
    private List<EnrichedGroup> LeaveOutBurnedInDuplicates(List<EnrichedGroup> groups, SubscriptionRun run)
    {
        var duplicates = BurnedInSubtitleVariants.FindDuplicates(groups.SelectMany(group => group.Versions).Select(version => version.Entry).ToList());
        foreach (var duplicate in duplicates)
        {
            _logger.LogDebug("Skipping '{Title}' (ID: {Id}): the same version without burned-in subtitles is listed too.", duplicate.Title, duplicate.Id);
            run.Note(RunOutcome.Skipped, duplicate, RunTexts.BurnedInSubtitles);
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

    /// <summary>
    /// Notes the entries that are not looked at any more after a broadcaster was asked: its own versions took their place, or it
    /// did not answer and the programme has to wait.
    /// </summary>
    private async Task NoteReplacedAsync(IReadOnlyList<ResultGroupDto> listed, IReadOnlyList<ResultGroupDto> completed, IVersionFinder finder, Subscription subscription, SubscriptionRun run)
    {
        // Not by value: a version of the broadcaster can look like the entry it was made from.
        var remaining = completed.SelectMany(group => group.Versions).ToHashSet<ResultItemDto>(ReferenceEqualityComparer.Instance);
        var answered = remaining.Select(entry => finder.GetProgramme(entry.WebsiteUrl)).ToHashSet();
        foreach (var entry in listed.SelectMany(group => group.Versions))
        {
            if (remaining.Remove(entry))
            {
                continue;
            }

            if (answered.Contains(finder.GetProgramme(entry.WebsiteUrl)))
            {
                run.Note(RunOutcome.Skipped, entry, RunTexts.GetReplaced(finder.Broadcaster), counts: false);
                continue;
            }

            // What was downloaded before does not wait for anything.
            var isKnown = !subscription.IgnoreHistory && await _duplicateFinder.IsInHistoryAsync(entry, subscription.Id).ConfigureAwait(false);
            run.Note(isKnown ? RunOutcome.Existing : RunOutcome.Waiting, entry, isKnown ? RunTexts.InHistory : RunTexts.GetNoAnswer(finder.Broadcaster));
        }
    }

    /// <inheritdoc/>
    public Task<List<DownloadJob>> GetJobsForSubscriptionAsync(
        Subscription subscription,
        bool downloadSubtitles,
        CancellationToken cancellationToken)
    {
        var run = new SubscriptionRun(subscription.Id, subscription.Name);
        return CreateJobsAsync(CheckVersionsAsync(subscription, honorHistory: true, keepUnanswered: false, run, cancellationToken), subscription, downloadSubtitles, run, cancellationToken)
            .Select(created => created.Job)
            .ToListAsync(cancellationToken)
            .AsTask();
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

    private async IAsyncEnumerable<(DownloadJob Job, PlannedVersion Version)> CreateJobsAsync(
        IAsyncEnumerable<DuplicateCheck> checks,
        Subscription subscription,
        bool downloadSubtitles,
        SubscriptionRun run,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var settings = JobSettings.ForSubscription(subscription, downloadSubtitles);
        var failures = 0;
        var names = new Dictionary<string, Programme>();
        await foreach (var check in checks.ConfigureAwait(false))
        {
            var known = await _knownVideoFinder.FindAsync(check, subscription.Id, cancellationToken).ConfigureAwait(false);
            var versions = await _sameTitleResolver.ResolveAsync(GoBy(known, check.Missing), settings.Context, names, cancellationToken).ConfigureAwait(false);
            if (versions is null || await PlaceAsync(versions, settings, cancellationToken).ConfigureAwait(false) is not { } missing)
            {
                _logger.LogInformation("'{Title}' for subscription '{SubscriptionName}' waits for the next run, because its video is still loading or cannot be read now.", check.Missing[0].Entry.Title, subscription.Name);
                run.Note(RunOutcome.Waiting, check.Missing[0].Entry, RunTexts.VideoNotReady, check.Missing[0].Plan);
                continue;
            }

            var jobs = new List<(DownloadJob Job, PlannedVersion Version)>();

            // Every video needs subtitles that go by its name. If only soundtracks are missing, the video is already there and
            // one of them brings the subtitles along.
            var isVideoThere = missing.TrueForAll(version => version.Plan.FileType == FileType.Audio);
            var needsVideo = false;

            // The main video comes first. If it has no fitting resolution, the next version has to bring the picture.
            foreach (var planned in missing)
            {
                var version = needsVideo && CanBeMainVideo(planned) ? ToMainVideo(planned) : planned;
                var takesSubtitles = version.Plan.FileType != FileType.Audio || (isVideoThere && ReferenceEquals(planned, missing[0]));
                if (downloadSubtitles && takesSubtitles && version.Entry.SubtitlePlaylists.Count > 0)
                {
                    // Each further request could take as long as the timeout.
                    var completed = failures < MaxSubtitleFailures ? await AddSubtitlesAsync(version, check, subscription, cancellationToken).ConfigureAwait(false) : null;
                    if (completed is null)
                    {
                        // Once the video is in the history, nothing would look for them again.
                        failures++;
                        _logger.LogInformation("'{Title}' (ID: {Id}) for subscription '{SubscriptionName}' waits for the next run, because arte's subtitles could not be read.", version.Entry.Title, version.Entry.Id, subscription.Name);
                        run.Note(RunOutcome.Waiting, version.Entry, RunTexts.NoSubtitlesFromArte, version.Plan);
                        continue;
                    }

                    failures = 0;
                    version = completed;
                }

                var job = await CreateJobAsync(version, settings, subscription, run, cancellationToken).ConfigureAwait(false);
                if (job is not null)
                {
                    jobs.Add((job, version));
                }

                if (IsMainVideo(version.Plan))
                {
                    needsVideo = job is null;
                }
            }

            // Only now: how the versions of an episode are saved can depend on whether its video is in the queue.
            foreach (var job in jobs)
            {
                yield return job;
            }
        }
    }

    private static IReadOnlyList<PlannedVersion> GoBy(string? video, IReadOnlyList<PlannedVersion> versions) => video is null
        ? versions
        : versions.Select(version => version.WithPlan(plan => plan with { KnownVideoPath = video })).ToList();

    /// <summary>
    /// Adapts the missing versions to the video that is already there, the main video first. Returns null if they have to wait for it.
    /// </summary>
    private async Task<List<PlannedVersion>?> PlaceAsync(IReadOnlyList<PlannedVersion> versions, JobSettings settings, CancellationToken cancellationToken)
    {
        var placed = new List<PlannedVersion>();
        foreach (var version in versions.OrderBy(version => !IsMainVideo(version.Plan)))
        {
            if (await _jobFactory.PlaceAsync(version, settings, cancellationToken).ConfigureAwait(false) is not { } fitting)
            {
                return null;
            }

            placed.Add(fitting);
        }

        return placed;
    }

    private async Task<DownloadJob?> CreateJobAsync(PlannedVersion version, JobSettings settings, Subscription subscription, SubscriptionRun run, CancellationToken cancellationToken)
    {
        var result = await _jobFactory.CreateAsync(version, settings, cancellationToken).ConfigureAwait(false);
        for (var i = 0; result.Job is null && i < version.Alternatives.Count; i++)
        {
            result = await _jobFactory.CreateAsync(version.Alternatives[i], settings, cancellationToken).ConfigureAwait(false);
        }

        if (result.Job is null)
        {
            run.Note(result.Failure == JobFailure.VideoNotReady ? RunOutcome.Waiting : RunOutcome.Failed, version.Entry, RunTexts.Of(result), version.Plan);
            _logger.LogWarning("Cannot download '{Title}' (ID: {Id}) for subscription '{SubscriptionName}': {Reason}.", version.Entry.Title, version.Entry.Id, subscription.Name, result.Text);
            return null;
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

    private static PlannedVersion ToMainVideo(PlannedVersion version) => version.WithPlan(plan => plan.ToMainVideo());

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
        SubscriptionRun run,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // For dry-run/test, we do not scan the disk for duplicate detection to avoid security risks (CA3003)
        // and because we want to test the query logic primarily.
        // We ensure IgnoreLocalFiles is set for this call.
        var testSub = subscription with { IgnoreLocalFiles = true };

        await foreach (var (item, plan) in CheckVersionsAsync(testSub, honorHistory: true, keepUnanswered: true, run, cancellationToken, TestPatience).SelectMany(check => check.Missing).ConfigureAwait(false))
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
    /// <param name="run">Gets the progress.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The groups retrieved from the API.</returns>
    private async IAsyncEnumerable<ResultGroupDto> QueryApiAsync(Subscription subscription, SubscriptionRun run, [EnumeratorCancellation] CancellationToken cancellationToken)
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
                // The client calls it an error, too, if the user ends the run.
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning(ex, "Could not retrieve search results for subscription '{SubscriptionName}' due to an API error.", subscription.Name);
                run.Warn($"Die Suche ist fehlgeschlagen: {RunTexts.Of(ex)}", isSearchIncomplete: true);
                yield break;
            }

            run.Report(RunStage.Searching, currentPage + 1, Math.Min(maxPages, (int)Math.Ceiling((double)result.QueryInfo.TotalResults / pageSize)));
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
