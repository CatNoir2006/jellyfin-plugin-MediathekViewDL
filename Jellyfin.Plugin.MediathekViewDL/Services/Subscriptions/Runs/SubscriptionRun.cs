using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// One run of a subscription: how far it is, and what it decided about every entry. Written by the run, read by the API at the
/// same time.
/// </summary>
public sealed class SubscriptionRun
{
    /// <summary>
    /// How many entries that need nothing are noted one by one. A search can find ten thousand.
    /// </summary>
    internal const int MaxUnimportantEntries = 5000;

    private readonly Lock _lock = new();
    private readonly List<RunLogEntry> _log = [];
    private readonly Dictionary<RunOutcome, int> _counts = [];
    private int _unimportant;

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
    /// Gets how many entries there are to decide about: those the search found, and what a broadcaster added to them.
    /// </summary>
    public int Total { get; private set; }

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
    /// Gets a value indicating whether it still has something to do.
    /// </summary>
    public bool IsActive => Status is RunStatus.Queued or RunStatus.Running;

    /// <summary>
    /// Gets or sets who wants to know the progress, 0 to 100.
    /// </summary>
    internal IProgress<double>? Listener { get; set; }

    /// <summary>
    /// Counts the entries with a decision.
    /// </summary>
    /// <param name="outcome">The decision.</param>
    /// <returns>The number, also of those that are not in the log any more.</returns>
    public int Count(RunOutcome outcome)
    {
        lock (_lock)
        {
            return _counts.GetValueOrDefault(outcome);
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
    /// <param name="title">The title, if it is better than that of the entry.</param>
    public void Note(RunOutcome outcome, ResultItemDto entry, string text, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_lock)
        {
            _counts[outcome] = _counts.GetValueOrDefault(outcome) + 1;
            if (!IsUnimportant(outcome) || ++_unimportant <= MaxUnimportantEntries)
            {
                _log.Add(new RunLogEntry(outcome, title ?? entry.Title, text, entry.Channel, entry.Timestamp, string.IsNullOrWhiteSpace(entry.WebsiteUrl) ? null : entry.WebsiteUrl));
            }
        }
    }

    /// <summary>
    /// Notes how many entries there are to decide about.
    /// </summary>
    /// <param name="count">The number.</param>
    internal void SetTotal(int count) => Total = count;

    /// <summary>
    /// Notes that something is missing, although the run goes on.
    /// </summary>
    /// <param name="message">What went wrong, in German for the user.</param>
    internal void Warn(string message) => ErrorMessage ??= message;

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
    internal void Start()
    {
        StartedAt = DateTimeOffset.UtcNow;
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

        // Last: whoever sees the status, sees everything else, too.
        Status = status;
    }

    /// <summary>
    /// Forgets the entries that needed nothing, once there is a newer run. The numbers stay.
    /// </summary>
    internal void Shorten()
    {
        lock (_lock)
        {
            _log.RemoveAll(entry => IsUnimportant(entry.Outcome));
            _log.TrimExcess();
        }
    }

    private static bool IsUnimportant(RunOutcome outcome) => outcome is RunOutcome.Skipped or RunOutcome.Existing;
}
