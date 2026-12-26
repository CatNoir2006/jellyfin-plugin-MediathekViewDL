using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// What a run decided about an entry, see <see cref="RunLogEntry"/>.
/// </summary>
public class SubscriptionRunRecordEntry
{
    /// <summary>
    /// Gets or sets the unique identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the run.
    /// </summary>
    public Guid RunId { get; set; }

    /// <summary>
    /// Gets or sets the run.
    /// </summary>
    public SubscriptionRunRecord? Run { get; set; }

    /// <summary>
    /// Gets or sets the decision.
    /// </summary>
    public RunOutcome Outcome { get; set; }

    /// <summary>
    /// Gets or sets what all entries of the same episode or film have in common.
    /// </summary>
    public string Episode { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the title.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets which version of the episode it is.
    /// </summary>
    public string? Version { get; set; }

    /// <summary>
    /// Gets or sets the reason.
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the channel.
    /// </summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets when it was broadcast (UTC).
    /// </summary>
    public DateTime BroadcastAt { get; set; }

    /// <summary>
    /// Gets or sets the page of the broadcaster.
    /// </summary>
    public string? WebsiteUrl { get; set; }
}
