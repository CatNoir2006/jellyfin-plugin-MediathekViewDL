using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Models;

/// <summary>
/// A run of a subscription.
/// </summary>
public sealed record SubscriptionRunDto
{
    /// <summary>
    /// Gets the identifier.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the subscription.
    /// </summary>
    public required Guid SubscriptionId { get; init; }

    /// <summary>
    /// Gets the name the subscription had.
    /// </summary>
    public required string SubscriptionName { get; init; }

    /// <summary>
    /// Gets how far it is.
    /// </summary>
    public required RunStatus Status { get; init; }

    /// <summary>
    /// Gets what it is doing, or null if it has ended.
    /// </summary>
    public RunStage? Stage { get; init; }

    /// <summary>
    /// Gets the progress, 0 to 100, or null if it has ended.
    /// </summary>
    public double? Progress { get; init; }

    /// <summary>
    /// Gets when it started.
    /// </summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// Gets when it ended.
    /// </summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// Gets what went wrong.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Gets how many episodes and films there are to decide about, the sum of the following numbers once the run has ended.
    /// </summary>
    public required int Total { get; init; }

    /// <summary>
    /// Gets how many were put into the download queue.
    /// </summary>
    public required int New { get; init; }

    /// <summary>
    /// Gets how many could not be put into the download queue.
    /// </summary>
    public required int Failed { get; init; }

    /// <summary>
    /// Gets how many wait for the next run.
    /// </summary>
    public required int Waiting { get; init; }

    /// <summary>
    /// Gets how many the subscription does not want.
    /// </summary>
    public required int Skipped { get; init; }

    /// <summary>
    /// Gets how many are already there.
    /// </summary>
    public required int Existing { get; init; }

    /// <summary>
    /// Gets the decisions, or null in the list of all runs. Older runs only have what is new, failed or waiting.
    /// </summary>
    public IReadOnlyList<RunLogEntry>? Log { get; init; }

    /// <summary>
    /// Creates the answer of the API.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="logFrom">How many of the decisions to leave out, or null for none of them.</param>
    /// <returns>The answer.</returns>
    public static SubscriptionRunDto Of(SubscriptionRun run, int? logFrom = null)
    {
        ArgumentNullException.ThrowIfNull(run);

        // First: once it has ended, nothing changes any more.
        var status = run.Status;
        var isActive = status is RunStatus.Queued or RunStatus.Running;
        return new SubscriptionRunDto
        {
            Id = run.Id,
            SubscriptionId = run.SubscriptionId,
            SubscriptionName = run.SubscriptionName,
            Status = status,
            Stage = isActive ? run.Stage : null,
            Progress = isActive ? run.Progress : null,
            StartedAt = run.StartedAt,
            EndedAt = isActive ? null : run.EndedAt,
            ErrorMessage = run.ErrorMessage,
            Total = run.Total,
            New = run.Count(RunOutcome.New),
            Failed = run.Count(RunOutcome.Failed),
            Waiting = run.Count(RunOutcome.Waiting),
            Skipped = run.Count(RunOutcome.Skipped),
            Existing = run.Count(RunOutcome.Existing),
            Log = logFrom is { } from ? run.GetLog(from) : null,
        };
    }

    /// <summary>
    /// Creates the answer of the API.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="logFrom">How many of the decisions to leave out, or null for none of them.</param>
    /// <returns>The answer.</returns>
    public static SubscriptionRunDto Of(SubscriptionRunRecord run, int? logFrom = null)
    {
        ArgumentNullException.ThrowIfNull(run);

        return new SubscriptionRunDto
        {
            Id = run.Id,
            SubscriptionId = run.SubscriptionId,
            SubscriptionName = run.SubscriptionName,
            Status = run.Status,
            StartedAt = run.StartedAt,
            EndedAt = run.EndedAt,
            ErrorMessage = run.ErrorMessage,
            Total = run.Total,
            New = run.New,
            Failed = run.Failed,
            Waiting = run.Waiting,
            Skipped = run.Skipped,
            Existing = run.Existing,
            Log = logFrom is not { } from ? null : run.Entries
                .Skip(from)
                .Select(entry => new RunLogEntry(entry.Outcome, entry.Episode, entry.Title, entry.Version, entry.Text, entry.Channel, entry.BroadcastAt, entry.WebsiteUrl))
                .ToList(),
        };
    }
}
