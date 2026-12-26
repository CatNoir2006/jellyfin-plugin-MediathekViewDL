using System;
using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// A run of a subscription that has ended.
/// </summary>
[Index(nameof(SubscriptionId), nameof(StartedAt))]
[Index(nameof(StartedAt))]
public class SubscriptionRunRecord
{
    /// <summary>
    /// Gets or sets the identifier.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the subscription.
    /// </summary>
    public Guid SubscriptionId { get; set; }

    /// <summary>
    /// Gets or sets the name the subscription had.
    /// </summary>
    public string SubscriptionName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how it ended.
    /// </summary>
    public RunStatus Status { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether it looked at everything there was.
    /// </summary>
    public bool IsComplete { get; set; }

    /// <summary>
    /// Gets or sets when it started (UTC).
    /// </summary>
    public DateTime StartedAt { get; set; }

    /// <summary>
    /// Gets or sets when it ended (UTC).
    /// </summary>
    public DateTime EndedAt { get; set; }

    /// <summary>
    /// Gets or sets what went wrong.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets how many episodes and films there were to decide about.
    /// </summary>
    public int Total { get; set; }

    /// <summary>
    /// Gets or sets how many were put into the download queue.
    /// </summary>
    public int New { get; set; }

    /// <summary>
    /// Gets or sets how many could not be put into the download queue.
    /// </summary>
    public int Failed { get; set; }

    /// <summary>
    /// Gets or sets how many had to wait for the next run.
    /// </summary>
    public int Waiting { get; set; }

    /// <summary>
    /// Gets or sets how many the subscription did not want.
    /// </summary>
    public int Skipped { get; set; }

    /// <summary>
    /// Gets or sets how many were already there.
    /// </summary>
    public int Existing { get; set; }

    /// <summary>
    /// Gets the decisions.
    /// </summary>
    public ICollection<SubscriptionRunRecordEntry> Entries { get; init; } = [];
}
