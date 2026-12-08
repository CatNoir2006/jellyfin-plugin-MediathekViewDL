using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// The information used to find the MediathekViewWeb entry of an episode or movie.
/// </summary>
public sealed record MediathekItemLookup
{
    /// <summary>
    /// Gets the path of the media file.
    /// </summary>
    public string? Path { get; init; }

    /// <summary>
    /// Gets the current name of the item (usually derived from the file name).
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the season number known to Jellyfin.
    /// </summary>
    public int? SeasonNumber { get; init; }

    /// <summary>
    /// Gets the episode number known to Jellyfin.
    /// </summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item is an episode (otherwise a movie).
    /// </summary>
    public bool IsEpisode { get; init; }

    /// <summary>
    /// Gets the topic (series name) to search in, for episodes.
    /// </summary>
    public string? SeriesTopic { get; init; }

    /// <summary>
    /// Gets the provider IDs of the item.
    /// </summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a value indicating whether a search in the MediathekViewWeb API may be performed when the
    /// entry cannot be resolved by ID or from the embedded metadata.
    /// </summary>
    public bool AllowSearch { get; init; } = true;
}
