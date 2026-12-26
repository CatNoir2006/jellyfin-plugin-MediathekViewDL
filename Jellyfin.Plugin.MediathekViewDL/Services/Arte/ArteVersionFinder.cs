using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <inheritdoc />
/// <remarks>
/// MediathekView has another title for every language ("Beforeigners" is "Przybysze" in Polish), so one search does not find
/// them all. The number of the programme in the address of the page is the same, and that is enough to ask arte. What it answers
/// is also better than what MediathekView has: the language of the original, and subtitles that are no part of the picture.
/// </remarks>
public partial class ArteVersionFinder : IArteVersionFinder
{
    /// <summary>
    /// How many programmes arte is asked about at once. The next run goes on with the others.
    /// </summary>
    internal const int MaxRequestedProgrammes = 250;

    /// <summary>
    /// After how many failures in a row arte counts as not available.
    /// </summary>
    internal const int MaxFailures = 3;

    private const int ParallelRequests = 4;

    private const int MaxWordsOfASeries = 3;

    private const string IdPrefix = "arte:";

    // In place of a programme: arte did not answer at all
    private const string Everything = "*";

    private const string BusyKey = "MediathekViewDL.arte.busy";

    // The same playlist has 1080p, 720p and 432p. So it fits every subscription, and the download takes the track it wants, see
    // VideoTrack. Only a player that opens a link chooses by itself. MediathekView lists the playlists of arte only with the second one.
    private static readonly int[] _playlistQualities = [3, 2, 1];

    private static readonly TimeSpan _sameCut = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan _lifetime = TimeSpan.FromDays(1);

    // Announced programmes are listed before they can be watched.
    private static readonly TimeSpan _lifetimeWithoutVersions = TimeSpan.FromHours(1);

    // At night there is another answer, and the first run then must not miss it.
    private static readonly TimeSpan _lifetimeOfRestriction = TimeSpan.FromMinutes(5);

    // An old answer is better than none, if arte cannot be asked again.
    private static readonly TimeSpan _maxLifetime = TimeSpan.FromDays(7);

    // Then the entries of MediathekView are better than nothing.
    private static readonly TimeSpan _maxWait = TimeSpan.FromDays(1);

    private readonly IArteClient _arteClient;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ArteVersionFinder> _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArteVersionFinder"/> class.
    /// </summary>
    /// <param name="arteClient">The client for arte.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    public ArteVersionFinder(IArteClient arteClient, IMemoryCache cache, ILogger<ArteVersionFinder> logger, TimeProvider? timeProvider = null)
    {
        _arteClient = arteClient;
        _cache = cache;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResultGroupDto>> CompleteAsync(IReadOnlyList<ResultGroupDto> groups, bool keepUnanswered, CancellationToken cancellationToken, Action<int, int>? report = null, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(groups);

        var listed = groups.SelectMany(group => group.Versions).ToLookup(entry => ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl));
        var answers = await GetAnswersAsync(listed.Select(entries => entries.Key).OfType<string>().ToList(), report, patience, cancellationToken).ConfigureAwait(false);
        var completed = new List<ResultGroupDto>();
        var done = new HashSet<string>();
        var waiting = new HashSet<string>();
        var repeatedTitles = answers.Values
            .Where(answer => answer.Versions.Count > 0)
            .Select(answer => GetPage(answer.Versions))
            .Where(page => page.Subtitle is null)
            .GroupBy(page => page.Title)
            .Where(same => same.Count() > 1)
            .Select(same => same.Key)
            .ToHashSet();
        foreach (var group in groups)
        {
            var kept = new List<ResultItemDto>();
            var replaced = new List<string>();
            foreach (var entry in group.Versions)
            {
                if (ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) is not { } programme)
                {
                    kept.Add(entry);
                }
                else if (!answers.TryGetValue(programme, out var answer))
                {
                    waiting.Add(programme);
                    if (keepUnanswered)
                    {
                        kept.Add(entry);
                    }
                }
                else if (answer.Versions.Count == 0)
                {
                    kept.Add(entry);
                }
                else if (done.Add(programme))
                {
                    replaced.Add(programme);
                }
            }

            if (kept.Count > 0)
            {
                completed.Add(group with { Versions = kept });
            }

            completed.AddRange(replaced.SelectMany(programme => CreateEntries(programme, answers[programme].Versions, listed[programme].ToList(), repeatedTitles)).Select(ResultGroupDto.FromSingleVersion));
        }

        if (waiting.Count > 0 && !keepUnanswered)
        {
            _logger.LogInformation("{Count} programmes of arte wait for the next run, because arte was not asked about them yet.", waiting.Count);
        }

        return completed;
    }

    /// <inheritdoc />
    public bool IsAgeRestricted(string programme) => _cache.Get<Answer>(GetKey(programme))?.IsAgeRestricted == true;

    /// <inheritdoc />
    public async Task<ResultItemDto?> AddSubtitlesAsync(ResultItemDto entry, IReadOnlySet<string>? languages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.SubtitlePlaylists.Count == 0)
        {
            return entry;
        }

        var subtitles = new List<SubtitleUrlDto>();
        foreach (var playlist in entry.SubtitlePlaylists)
        {
            if (await _arteClient.GetSubtitlesAsync(playlist, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                return null;
            }

            subtitles.AddRange(found);
        }

        return entry with
        {
            SubtitleUrls = subtitles
                .Where(subtitle => languages is null || languages.Contains(subtitle.Language!))
                .DistinctBy(subtitle => (subtitle.Language, subtitle.Kind))
                .OrderBy(subtitle => subtitle.Language != "deu")
                .ThenBy(subtitle => subtitle.Kind)
                .ToList(),
        };
    }

    private static IEnumerable<ResultItemDto> CreateEntries(string programme, IReadOnlyList<ArteProgrammeVersion> versions, List<ResultItemDto> listed, HashSet<string> repeatedTitles)
    {
        // If the pages have cuts of their own, each one is best for its own language.
        var chosen = versions
            .GroupBy(version => version.Code)
            .Select(same => same.FirstOrDefault(version => LanguageCode.Normalize(version.Page) == version.Language) ?? same.First())
            .ToList();
        var replaced = listed.ToLookup(entry => FindVersion(entry, versions, chosen));

        // It names all versions.
        var page = GetPage(versions);
        var title = GetTitle(programme, versions, repeatedTitles);
        foreach (var version in chosen)
        {
            var former = replaced[version].ToList();
            var template = former.FirstOrDefault() ?? listed[0];
            yield return template with
            {
                // The ID of MediathekView, if there is one: with it, Jellyfin finds the metadata again.
                Id = former.Count > 0 ? template.Id : $"{IdPrefix}{programme}:{version.Code}",
                Title = title,
                Description = page.Description ?? template.Description,
                WebsiteUrl = page.Url,
                Channel = $"ARTE.{version.Page.ToUpperInvariant()}",
                Duration = version.Duration > TimeSpan.Zero ? version.Duration : template.Duration,
                Size = null,
                Language = version.Language,
                HasAudiodescription = ArteVersion.FromCode(version.Code)?.HasAudioDescription,
                VideoUrls = _playlistQualities.Select(quality => new VideoUrlDto { Url = version.VideoUrl, Quality = quality }).ToList(),
                SubtitleUrls = [],
                SubtitlePlaylists = GetSubtitlePlaylists(versions, version),
                Replaces = former,
            };
        }

        // A language arte does not offer any more, but MediathekView still lists.
        foreach (var entry in replaced[null])
        {
            yield return entry;
        }
    }

    // The German one, even if it has no video yet. If it does not know the programme at all, the French one.
    private static ArtePage GetPage(IReadOnlyList<ArteProgrammeVersion> versions) => versions[0].GermanPage
        ?? new ArtePage(versions[0].PageUrl, versions[0].Title, versions[0].Subtitle, versions[0].Description);

    /// <summary>
    /// Gets the title of the first page. If that is only the one of the series, all its episodes would be the same file: the
    /// German page calls each "28 Minuten", and what it is about is only on the French one. The title of an episode is longer,
    /// "Re: Trump treibt US-Forscher nach Europa".
    /// </summary>
    private static string GetTitle(string programme, IReadOnlyList<ArteProgrammeVersion> versions, HashSet<string> repeatedTitles)
    {
        var (_, title, subtitle, _) = GetPage(versions);
        if (subtitle is null && ArteEpisodeUrl.IsPartOfSeries(programme) && (repeatedTitles.Contains(title) || title.Split(' ').Length <= MaxWordsOfASeries))
        {
            subtitle = versions.Select(version => version.Subtitle).FirstOrDefault(other => other is not null);
        }

        return subtitle is null ? title : $"{title} - {subtitle}";
    }

    // Older programmes have a stream of its own for every version, each with its own subtitles. All of them fit, unless they
    // belong to another cut.
    private static List<string> GetSubtitlePlaylists(IReadOnlyList<ArteProgrammeVersion> versions, ArteProgrammeVersion wanted) => versions
        .Where(version => (version.Duration - wanted.Duration).Duration() <= _sameCut)
        .DistinctBy(version => StreamId().Match(version.VideoUrl).Value)
        .Select(version => version.PagePlaylistUrl)
        .ToList();

    private static ArteProgrammeVersion? FindVersion(ResultItemDto entry, IReadOnlyList<ArteProgrammeVersion> versions, List<ArteProgrammeVersion> chosen)
    {
        // An entry without a code has the playlist of the page. It starts with the first version, which is not always German.
        var code = entry.VideoUrls.Select(video => ArteVersion.ReadCode(video.Url)).FirstOrDefault(code => code is not null) ?? versions[0].Code;
        var described = ArteVersion.FromCode(code);
        return chosen.Find(version => version.Code == code)
            ?? chosen.Find(version => ArteVersion.FromCode(version.Code) is { } other && (other.Language, other.HasAudioDescription) == (described?.Language, described?.HasAudioDescription));
    }

    /// <summary>
    /// Gets what arte answered for the programmes. Those it could not be asked about are missing, at most for a day.
    /// </summary>
    private async Task<Dictionary<string, Answer>> GetAnswersAsync(List<string> programmes, Action<int, int>? report, TimeSpan? patience, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var known = programmes.ToDictionary(programme => programme, GetKnownAnswer);

        // Those without an answer first, then the oldest: with many programmes, every one of them has its turn. But one that
        // always fails must not keep the others from it.
        var outdated = known
            .Where(pair => pair.Value is not { } answer || now - answer.Time >= (answer.Versions.Count > 0 ? _lifetime : _lifetimeWithoutVersions))
            .OrderBy(pair => _cache.TryGetValue(GetFailureKey(pair.Key), out _))
            .ThenBy(pair => pair.Value?.Time)
            .Select(pair => pair.Key)
            .Take(MaxRequestedProgrammes)
            .ToList();

        var (failures, done) = (_cache.TryGetValue(BusyKey, out _) ? MaxFailures : 0, 0);
        var reporting = new Lock();
        var answers = new ConcurrentDictionary<string, Answer>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(patience ?? Timeout.InfiniteTimeSpan);
        var options = new ParallelOptions { MaxDegreeOfParallelism = ParallelRequests, CancellationToken = limit.Token };
        try
        {
            await Parallel.ForEachAsync(outdated, options, async (programme, token) =>
            {
                await AskAsync(programme, token).ConfigureAwait(false);
                lock (reporting)
                {
                    report?.Invoke(++done, outdated.Count);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Asking arte took too long, {Count} programmes have to wait.", outdated.Count - done);
        }

        // If other subscriptions always ask too often before this one, its programmes must not wait for ever.
        if (_cache.TryGetValue(BusyKey, out _))
        {
            outdated.Where(programme => !answers.ContainsKey(programme)).ToList().ForEach(programme => Remember(GetWaitingKey(programme), now));
        }

        var nothing = new Answer(now, []);
        return known
            .Select(pair => (pair.Key, Value: answers.GetValueOrDefault(pair.Key) ?? pair.Value ?? (HasWaitedLongEnough(pair.Key, now) ? nothing : null)))
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value!);

        async Task AskAsync(string programme, CancellationToken token)
        {
            if (Volatile.Read(ref failures) >= MaxFailures)
            {
                // Each further one could take as long as the timeout.
                return;
            }

            IReadOnlyList<ArteProgrammeVersion>? versions;
            var isAgeRestricted = false;
            try
            {
                versions = await _arteClient.GetVersionsAsync(programme, token).ConfigureAwait(false);
            }
            catch (ArteAgeRestrictionException)
            {
                (versions, isAgeRestricted) = ([], true);
            }
            catch (ArteBusyException ex)
            {
                // The programme is not to blame. The next run goes on with it.
                if (Interlocked.Exchange(ref failures, MaxFailures) < MaxFailures)
                {
                    _logger.LogWarning("arte wants to be asked less often. It is left alone for {Seconds:0} seconds, the next run goes on with the other programmes.", ex.RetryAfter.TotalSeconds);
                }

                _cache.Set(BusyKey, true, ex.RetryAfter);
                RememberFailure(Everything, now);
                return;
            }

            if (versions is null)
            {
                Interlocked.Increment(ref failures);
                RememberFailure(programme, now);
                RememberFailure(Everything, now);
                return;
            }

            Interlocked.Exchange(ref failures, 0);
            _cache.Remove(GetFailureKey(programme));
            _cache.Remove(GetWaitingKey(programme));
            _cache.Remove(GetFailureKey(Everything));
            answers[programme] = _cache.Set(GetKey(programme), new Answer(now, versions, isAgeRestricted), _maxLifetime);
        }

        Answer? GetKnownAnswer(string programme)
        {
            var answer = _cache.Get<Answer>(GetKey(programme));
            return answer is { IsAgeRestricted: true } && now - answer.Time >= _lifetimeOfRestriction ? null : answer;
        }
    }

    private static string GetKey(string programme) => $"MediathekViewDL.{IdPrefix}{programme}";

    private static string GetFailureKey(string programme) => $"{GetKey(programme)}.failing";

    private static string GetWaitingKey(string programme) => $"{GetKey(programme)}.waiting";

    private void RememberFailure(string programme, DateTimeOffset now) => Remember(GetFailureKey(programme), now);

    // Keeps the first time.
    private void Remember(string key, DateTimeOffset now) => _cache.GetOrCreate(key, entry =>
    {
        entry.AbsoluteExpirationRelativeToNow = _maxLifetime;
        return now;
    });

    private bool HasWaitedLongEnough(string programme, DateTimeOffset now) => new[] { GetFailureKey(programme), GetWaitingKey(programme), GetFailureKey(Everything) }
        .Any(key => _cache.TryGetValue(key, out DateTimeOffset since) && now - since >= _maxWait);

    [GeneratedRegex("(?<=/Generate/)[^/]+")]
    private static partial Regex StreamId();

    private sealed record Answer(DateTimeOffset Time, IReadOnlyList<ArteProgrammeVersion> Versions, bool IsAgeRestricted = false);
}
