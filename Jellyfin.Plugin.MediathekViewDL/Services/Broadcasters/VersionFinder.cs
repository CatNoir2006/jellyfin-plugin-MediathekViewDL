using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;

/// <summary>
/// Puts the versions a broadcaster names itself in place of the entries of MediathekView. This part is the same for all: whom to ask
/// first, how long an answer counts, and what waits without one.
/// </summary>
/// <typeparam name="T">What the broadcaster answers for a programme.</typeparam>
public abstract class VersionFinder<T> : IVersionFinder
{
    /// <summary>
    /// How many programmes a broadcaster is asked about at once. The next run goes on with the others.
    /// </summary>
    internal const int MaxRequestedProgrammes = 250;

    /// <summary>
    /// After how many failures in a row a broadcaster counts as not available.
    /// </summary>
    internal const int MaxFailures = 3;

    private const int ParallelRequests = 4;

    // In place of a programme: the broadcaster did not answer at all
    private const string Everything = "*";

    private static readonly TimeSpan _lifetime = TimeSpan.FromDays(1);

    // Announced programmes are listed before they can be watched. But many old pages are gone for good.
    private static readonly TimeSpan _lifetimeWithoutVersions = TimeSpan.FromHours(1);
    private static readonly TimeSpan _maxAgeOfNews = TimeSpan.FromDays(7);

    // At night there is another answer, and the first run then must not miss it.
    private static readonly TimeSpan _lifetimeOfRestriction = TimeSpan.FromMinutes(5);

    // An old answer is better than none, if the broadcaster cannot be asked again.
    private static readonly TimeSpan _maxLifetime = TimeSpan.FromDays(7);

    // Then the entries of MediathekView are better than nothing.
    private static readonly TimeSpan _maxWait = TimeSpan.FromDays(1);

    // One that was not asked for longer than that says nothing about today.
    private static readonly TimeSpan _maxOutage = TimeSpan.FromDays(30);

    private readonly IMemoryCache _cache;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IOutageLog? _outages;

    /// <summary>
    /// Initializes a new instance of the <see cref="VersionFinder{T}"/> class.
    /// </summary>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart, null to only do so until then.</param>
    protected VersionFinder(IMemoryCache cache, ILogger logger, TimeProvider? timeProvider, IOutageLog? outages)
    {
        _outages = outages;
        _cache = cache;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public abstract string Broadcaster { get; }

    /// <summary>
    /// Gets what the IDs of this broadcaster begin with, for entries MediathekView does not have, and for the cache.
    /// </summary>
    protected abstract string IdPrefix { get; }

    /// <summary>
    /// Gets how many programmes the broadcaster is asked about in one run.
    /// </summary>
    protected virtual int MaxProgrammes => MaxRequestedProgrammes;

    private string BusyKey => GetKey("busy");

    /// <inheritdoc />
    public abstract bool IsWanted(BaseDownloadSettings settings);

    /// <inheritdoc />
    public abstract string? GetProgramme(string? websiteUrl);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResultGroupDto>> CompleteAsync(IReadOnlyList<ResultGroupDto> groups, bool keepUnanswered, CancellationToken cancellationToken, Action<int, int>? report = null, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(groups);

        var listed = groups.SelectMany(group => group.Versions).ToLookup(entry => GetProgramme(entry.WebsiteUrl));
        var now = _timeProvider.GetUtcNow();
        var isNew = listed.Where(entries => entries.Any(entry => now - entry.Timestamp < _maxAgeOfNews)).Select(entries => entries.Key).ToHashSet();
        var answers = await GetAnswersAsync(listed.Select(entries => entries.Key).OfType<string>().ToList(), isNew.Contains, report, patience, cancellationToken).ConfigureAwait(false);
        var completed = new List<ResultGroupDto>();
        var done = new HashSet<string>();
        var waiting = new HashSet<string>();
        var known = answers.ToDictionary(pair => pair.Key, pair => pair.Value.Versions);
        foreach (var group in groups)
        {
            var kept = new List<ResultItemDto>();
            var replaced = new List<string>();
            foreach (var entry in group.Versions)
            {
                if (GetProgramme(entry.WebsiteUrl) is not { } programme)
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

            completed.AddRange(replaced.SelectMany(programme => CreateGroups(programme, known, listed[programme].ToList())));
        }

        if (waiting.Count > 0 && !keepUnanswered)
        {
            _logger.LogInformation("{Count} programmes wait for the next run, because {Broadcaster} was not asked about them yet.", waiting.Count, Broadcaster);
        }

        return completed;
    }

    /// <inheritdoc />
    public int? GetAgeRestriction(string programme) => _cache.Get<Answer>(GetKey(programme))?.MinimumAge;

    /// <summary>
    /// Asks the broadcaster about a programme.
    /// </summary>
    /// <param name="programme">The programme.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer, empty if the broadcaster has nothing for it, or null if there was none that can be read.</returns>
    protected abstract Task<IReadOnlyList<T>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken);

    /// <summary>
    /// Creates what is put in place of the entries of a programme.
    /// </summary>
    /// <param name="programme">The programme.</param>
    /// <param name="answers">What the broadcaster answered for it and for all others of the search.</param>
    /// <param name="listed">The entries of MediathekView, at least one.</param>
    /// <returns>The groups.</returns>
    protected abstract IEnumerable<ResultGroupDto> CreateGroups(string programme, IReadOnlyDictionary<string, IReadOnlyList<T>> answers, IReadOnlyList<ResultItemDto> listed);

    /// <summary>
    /// Gets what the broadcaster answered for the programmes. Those it could not be asked about are missing, at most for a day.
    /// </summary>
    private async Task<Dictionary<string, Answer>> GetAnswersAsync(List<string> programmes, Predicate<string> isNew, Action<int, int>? report, TimeSpan? patience, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var known = programmes.ToDictionary(programme => programme, GetKnownAnswer);

        // Those without an answer first, then the oldest: with many programmes, every one of them has its turn. But one that
        // always fails must not keep the others from it.
        var outdated = known
            .Where(pair => pair.Value is not { } answer || now - answer.Time >= (answer.Versions.Count == 0 && isNew(pair.Key) ? _lifetimeWithoutVersions : _lifetime))
            .OrderBy(pair => _cache.TryGetValue(GetFailureKey(pair.Key), out _))
            .ThenBy(pair => pair.Value?.Time)
            .Select(pair => pair.Key)
            .Take(MaxProgrammes)
            .ToList();

        var (failures, done) = (_cache.TryGetValue(BusyKey, out _) ? MaxFailures : 0, 0);
        var isBusy = failures > 0;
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
            _logger.LogDebug("Asking {Broadcaster} took too long, {Count} programmes have to wait.", Broadcaster, outdated.Count - done);
        }

        // If other subscriptions always ask too often before this one, its programmes must not wait for ever.
        if (_cache.TryGetValue(BusyKey, out _))
        {
            outdated.Where(programme => !answers.ContainsKey(programme)).ToList().ForEach(programme => Remember(GetWaitingKey(programme), now));
        }

        NoteOutage(!answers.IsEmpty, now);
        var nothing = new Answer(now, []);
        return known
            .Select(pair => (pair.Key, Value: answers.GetValueOrDefault(pair.Key) ?? pair.Value ?? (HasWaitedLongEnough(pair.Key, now) ? nothing : null)))
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value!);

        async Task AskAsync(string programme, CancellationToken token)
        {
            // An answer to another request resets the failures, but "too many requests" stays true.
            if (Volatile.Read(ref isBusy) || Volatile.Read(ref failures) >= MaxFailures)
            {
                // Each further one could take as long as the timeout.
                return;
            }

            IReadOnlyList<T>? versions;
            int? minimumAge = null;
            try
            {
                versions = await AskBroadcasterAsync(programme, token).ConfigureAwait(false);
            }
            catch (AgeRestrictionException ex)
            {
                (versions, minimumAge) = ([], ex.Age);
            }
            catch (BroadcasterBusyException ex)
            {
                // The programme is not to blame. The next run goes on with it.
                if (!Interlocked.Exchange(ref isBusy, true))
                {
                    _logger.LogWarning("{Broadcaster} wants to be asked less often. It is left alone for {Seconds:0} seconds, the next run goes on with the other programmes.", Broadcaster, ex.RetryAfter.TotalSeconds);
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
            answers[programme] = _cache.Set(GetKey(programme), new Answer(now, versions, minimumAge), _maxLifetime);
        }

        Answer? GetKnownAnswer(string programme)
        {
            var answer = _cache.Get<Answer>(GetKey(programme));
            return answer is { MinimumAge: not null } && now - answer.Time >= _lifetimeOfRestriction ? null : answer;
        }
    }

    private string GetKey(string programme) => $"MediathekViewDL.{IdPrefix}{programme}";

    private string GetFailureKey(string programme) => $"{GetKey(programme)}.failing";

    private string GetWaitingKey(string programme) => $"{GetKey(programme)}.waiting";

    private void RememberFailure(string programme, DateTimeOffset now) => Remember(GetFailureKey(programme), now);

    /// <summary>
    /// Keeps since when the broadcaster does not answer at all. A server that is restarted every day would wait for ever otherwise.
    /// </summary>
    private void NoteOutage(bool hasAnswered, DateTimeOffset now)
    {
        DateTimeOffset? failing = _cache.TryGetValue(GetFailureKey(Everything), out DateTimeOffset since) ? since : null;
        if (hasAnswered || (failing is not null && !(_outages?.GetStart(Broadcaster) is { } start && now - start < _maxOutage)))
        {
            _outages?.SetStart(Broadcaster, failing);
        }
    }

    // Keeps the first time.
    private void Remember(string key, DateTimeOffset now) => _cache.GetOrCreate(key, entry =>
    {
        entry.AbsoluteExpirationRelativeToNow = _maxLifetime;
        return now;
    });

    private bool HasWaitedLongEnough(string programme, DateTimeOffset now) => new[] { GetFailureKey(programme), GetWaitingKey(programme), GetFailureKey(Everything) }
        .Any(key => _cache.TryGetValue(key, out DateTimeOffset since) && now - since >= _maxWait)
        || (_cache.TryGetValue(GetFailureKey(Everything), out _) && now - _outages?.GetStart(Broadcaster) >= _maxWait);

    private sealed record Answer(DateTimeOffset Time, IReadOnlyList<T> Versions, int? MinimumAge = null);
}
