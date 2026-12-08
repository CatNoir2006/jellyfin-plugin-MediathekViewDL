using System;
using System.Collections.Generic;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Metadata of a single MediathekViewWeb entry, resolved either from the API or from the
/// metadata embedded into a downloaded file.
/// </summary>
public sealed record MediathekItemMetadata
{
    /// <summary>
    /// Gets the MediathekViewWeb ID, if known.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>
    /// Gets the cleaned title (without season/episode markers, accessibility tags, etc.).
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the original, unmodified title as provided by MediathekViewWeb.
    /// </summary>
    public required string OriginalTitle { get; init; }

    /// <summary>
    /// Gets the topic (show / series name).
    /// </summary>
    public string Topic { get; init; } = string.Empty;

    /// <summary>
    /// Gets the broadcaster / channel.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>
    /// Gets the description.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the broadcast timestamp.
    /// </summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>
    /// Gets the duration.
    /// </summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>
    /// Gets the broadcaster's website URL.
    /// </summary>
    public string? WebsiteUrl { get; init; }

    /// <summary>
    /// Gets the season number.
    /// </summary>
    public int? SeasonNumber { get; init; }

    /// <summary>
    /// Gets the episode number.
    /// </summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>
    /// Gets the absolute episode number.
    /// </summary>
    public int? AbsoluteEpisodeNumber { get; init; }

    /// <summary>
    /// Gets the subtitle urls (all known formats) of the entry.
    /// </summary>
    public IReadOnlyList<SubtitleUrlDto> SubtitleUrls { get; init; } = [];

    /// <summary>
    /// Gets the source the metadata was resolved from.
    /// </summary>
    public MediathekMetadataSource Source { get; init; }
}
