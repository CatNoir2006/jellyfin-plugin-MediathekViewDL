using System;
using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// An episode or film in the download history. Null always means that something is not known.
/// </summary>
[Index(nameof(SubscriptionId), nameof(GroupKey))]
public class HistoryEpisode
{
    /// <summary>
    /// Gets or sets the unique identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the subscription, or null if it was downloaded by hand.
    /// </summary>
    public Guid? SubscriptionId { get; set; }

    /// <summary>
    /// Gets or sets the key that all versions share, whenever they appear. Null if there is only one the plugin made up: that one
    /// can be another in the next run.
    /// </summary>
    public string? GroupKey { get; set; }

    /// <summary>
    /// Gets or sets where the key comes from.
    /// </summary>
    public GroupKeyOrigin? GroupKeyOrigin { get; set; }

    /// <summary>
    /// Gets or sets what it is of the episode. A trailer is no version of it.
    /// </summary>
    public VideoKind? Kind { get; set; }

    /// <summary>
    /// Gets or sets the part, if the broadcaster shows the episode as several videos.
    /// </summary>
    public int? PartNumber { get; set; }

    /// <summary>
    /// Gets or sets the name of the series.
    /// </summary>
    public string? SeriesName { get; set; }

    /// <summary>
    /// Gets or sets the title.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the season number.
    /// </summary>
    public int? SeasonNumber { get; set; }

    /// <summary>
    /// Gets or sets the episode number within the season.
    /// </summary>
    public int? EpisodeNumber { get; set; }

    /// <summary>
    /// Gets or sets the episode number counted through all seasons.
    /// </summary>
    public int? AbsoluteEpisodeNumber { get; set; }

    /// <summary>
    /// Gets or sets when it was broadcast (UTC).
    /// </summary>
    public DateTime? BroadcastAt { get; set; }

    /// <summary>
    /// Gets the versions.
    /// </summary>
    public ICollection<HistoryVersion> Versions { get; init; } = [];
}
