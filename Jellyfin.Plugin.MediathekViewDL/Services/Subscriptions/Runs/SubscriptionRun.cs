using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// One run of a subscription: how far it is, and what it decided about every entry. Written by the run, read by the API at the
/// same time.
/// </summary>
/// <remarks>
/// The log has every entry, but the numbers are those of the episodes and films: nobody wants to know that twelve episodes are 78
/// entries in all languages.
/// </remarks>
public sealed class SubscriptionRun
{
    /// <summary>
    /// How many entries that need nothing are noted one by one. A search can find ten thousand.
    /// </summary>
    internal const int MaxUnimportantEntries = 5000;

    // What the user has to know first. An episode has the first one that any of its entries has.
    private static readonly RunOutcome[] _byImportance = [RunOutcome.Failed, RunOutcome.New, RunOutcome.Waiting, RunOutcome.Existing, RunOutcome.Skipped];

    private readonly Lock _lock = new();
    private readonly List<RunLogEntry> _log = [];
    private readonly Dictionary<string, RunOutcome?> _episodes = [];
    private readonly Dictionary<string, string> _episodesOfEntries = [];
    private readonly Dictionary<string, List<RunLogEntry>> _replaced = [];
    private int _unimportant;
    private bool _isSearchIncomplete;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubscriptionRun"/> class.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="subscriptionName">Its name. The user can change it later.</param>
    public SubscriptionRun(Guid subscriptionId, string subscriptionName)
    {
        SubscriptionId = subscriptionId;
        SubscriptionName = subscriptionName;
    }

    /// <summary>
    /// Gets the identifier.
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// Gets the subscription.
    /// </summary>
    public Guid SubscriptionId { get; }

    /// <summary>
    /// Gets the name of the subscription.
    /// </summary>
    public string SubscriptionName { get; }

    /// <summary>
    /// Gets how far it is.
    /// </summary>
    public RunStatus Status { get; private set; }

    /// <summary>
    /// Gets what it is doing, or what it did last.
    /// </summary>
    public RunStage Stage { get; private set; }

    /// <summary>
    /// Gets the progress, 0 to 100.
    /// </summary>
    public double Progress { get; private set; }

    /// <summary>
    /// Gets how many episodes and films there are to decide about, as far as it is known.
    /// </summary>
    public int Total
    {
        get
        {
            lock (_lock)
            {
                return _episodes.Count;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether anything was put into the download queue.
    /// </summary>
    public bool HasNews { get; private set; }

    /// <summary>
    /// Gets when it started, or when it was queued.
    /// </summary>
    public DateTimeOffset StartedAt { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets when it ended.
    /// </summary>
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>
    /// Gets what went wrong, in German for the user. Also a finished run can have missed something.
    /// </summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Gets the error it ended with.
    /// </summary>
    public Exception? Error { get; private set; }

    /// <summary>
    /// Gets a value indicating whether it looked at everything there is, so that the log is the one of all entries.
    /// </summary>
    public bool IsComplete => Status == RunStatus.Finished && !_isSearchIncomplete;

    /// <summary>
    /// Gets a value indicating whether it still has something to do.
    /// </summary>
    public bool IsActive => Status is RunStatus.Queued or RunStatus.Running;

    /// <summary>
    /// Gets or sets who wants to know the progress, 0 to 100.
    /// </summary>
    internal IProgress<double>? Listener { get; set; }

    /// <summary>
    /// Counts the episodes and films with a decision.
    /// </summary>
    /// <param name="outcome">The decision. If there are several for the versions of an episode, the most important one counts.</param>
    /// <returns>The number, also of those that are not in the log any more.</returns>
    public int Count(RunOutcome outcome)
    {
        lock (_lock)
        {
            return _episodes.Values.Count(known => known == outcome);
        }
    }

    /// <summary>
    /// Gets the decisions in the order they were made.
    /// </summary>
    /// <param name="from">How many of them to leave out, because they are known already.</param>
    /// <returns>A copy.</returns>
    public IReadOnlyList<RunLogEntry> GetLog(int from = 0)
    {
        lock (_lock)
        {
            return _log.Skip(from).ToList();
        }
    }

    /// <summary>
    /// Notes a decision about an entry.
    /// </summary>
    /// <param name="outcome">The decision.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="text">The reason, in German for the user.</param>
    /// <param name="plan">The plan of the version, if there is one. It has a better title.</param>
    /// <param name="counts">Whether it says something about the episode. Not if there are other entries in its place: then it is
    /// only shown together with the decision about them.</param>
    public void Note(RunOutcome outcome, ResultItemDto entry, string text, DownloadPlan? plan = null, bool counts = true)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_lock)
        {
            var episode = _episodesOfEntries.GetValueOrDefault(entry.Id) ?? ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) ?? entry.Id;
            var noted = new RunLogEntry(
                outcome,
                episode,
                plan is null ? entry.Title : RunTexts.TitleOf(plan),
                plan is null ? null : VersionLabel.Get(plan),
                text,
                entry.Channel,
                entry.Timestamp,
                string.IsNullOrWhiteSpace(entry.WebsiteUrl) ? null : entry.WebsiteUrl);
            if (!counts)
            {
                _replaced[episode] = [.. _replaced.GetValueOrDefault(episode, []), noted];
                return;
            }

            HasNews |= outcome == RunOutcome.New;
            var known = _episodes.GetValueOrDefault(episode);
            _episodes[episode] = known is { } other && Array.IndexOf(_byImportance, other) <= Array.IndexOf(_byImportance, outcome) ? other : outcome;
            Add(noted);
            if (_replaced.Remove(episode, out var replaced))
            {
                replaced.ForEach(Add);
            }
        }
    }

    /// <summary>
    /// Notes which entries belong to the same episode or film.
    /// </summary>
    /// <param name="episode">What they have in common.</param>
    /// <param name="entries">The entries.</param>
    internal void AddEpisode(string episode, IEnumerable<ResultItemDto> entries)
    {
        lock (_lock)
        {
            _episodes.TryAdd(episode, null);
            foreach (var entry in entries)
            {
                _episodesOfEntries[entry.Id] = episode;
            }
        }
    }

    /// <summary>
    /// Notes that something is missing, although the run goes on.
    /// </summary>
    /// <param name="message">What went wrong, in German for the user.</param>
    /// <param name="isSearchIncomplete">Whether entries can be missing altogether.</param>
    internal void Warn(string message, bool isSearchIncomplete = false)
    {
        ErrorMessage ??= message;
        _isSearchIncomplete |= isSearchIncomplete;
    }

    /// <summary>
    /// Notes how far a stage is.
    /// </summary>
    /// <param name="stage">The stage.</param>
    /// <param name="done">How much is done.</param>
    /// <param name="total">How much there is to do.</param>
    internal void Report(RunStage stage, int done, int total)
    {
        // Checking the episodes can mean to look into every video, so it takes the longest.
        var (start, share) = stage switch
        {
            RunStage.Searching => (0, 10),
            RunStage.Asking => (10, 20),
            _ => (30, 70),
        };
        Stage = stage;
        Progress = start + (share * (total > 0 ? Math.Min(1.0, (double)done / total) : 1));
        Listener?.Report(Progress);
    }

    /// <summary>
    /// Notes that it starts now.
    /// </summary>
    /// <param name="time">The time, null for now.</param>
    internal void Start(DateTimeOffset? time = null)
    {
        StartedAt = time ?? DateTimeOffset.UtcNow;
        Status = RunStatus.Running;
    }

    /// <summary>
    /// Notes how it ended.
    /// </summary>
    /// <param name="status">The status.</param>
    /// <param name="error">The error, if there was one.</param>
    internal void End(RunStatus status, Exception? error = null)
    {
        if (status == RunStatus.Finished)
        {
            Progress = 100;
        }

        Error = error;
        ErrorMessage = error is null ? ErrorMessage : RunTexts.Of(error);
        EndedAt = DateTimeOffset.UtcNow;
        Listener = null;
        lock (_lock)
        {
            _episodesOfEntries.Clear();
            _replaced.Clear();
        }

        // Last: whoever sees the status, sees everything else, too.
        Status = status;
    }

    private void Add(RunLogEntry entry)
    {
        if (!IsUnimportant(entry.Outcome) || ++_unimportant <= MaxUnimportantEntries)
        {
            _log.Add(entry);
        }
    }

    private static bool IsUnimportant(RunOutcome outcome) => outcome is RunOutcome.Skipped or RunOutcome.Existing;
}
