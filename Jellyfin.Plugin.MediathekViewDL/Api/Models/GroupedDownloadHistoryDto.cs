using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Models;

/// <summary>
/// Represents an episode or film in the download history, with the files of all its versions.
/// </summary>
public class GroupedDownloadHistoryDto
{
    /// <summary>
    /// Gets the unique identifier.
    /// </summary>
    public int Id { get; init; }

    /// <summary>
    /// Gets the subscription identifier.
    /// </summary>
    public Guid SubscriptionId { get; init; }

    /// <summary>
    /// Gets the title of the group.
    /// </summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// Gets the display name for the group.
    /// </summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>
    /// Gets the provider item identifier.
    /// </summary>
    public string ItemId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the latest timestamp in this group.
    /// </summary>
    public DateTimeOffset LatestTimestamp { get; init; }

    /// <summary>
    /// Gets the files, newest first.
    /// </summary>
    public IReadOnlyList<DownloadHistoryEntryDto> Entries { get; init; } = [];
}
