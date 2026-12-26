using System;
using System.Collections.Generic;
using System.Linq;
using MediathekView.Api.Models.ResourceItem;

namespace MediathekView.Api.Models;

/// <summary>
/// One MediathekView entry. It is a single version of an episode or film, see <see cref="ResultGroupDto"/>.
/// </summary>
public record ResultItemDto
{
    /// <summary>
    /// Gets the ID of the item.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Gets the title of the item.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// Gets the topic of the item.
    /// </summary>
    public required string Topic { get; init; }

    /// <summary>
    /// Gets the channel of the item.
    /// </summary>
    public required string Channel { get; init; }

    /// <summary>
    /// Gets the description of the item.
    /// </summary>
    public required string Description { get; init; }

    /// <summary>
    /// Gets the timestamp of the item.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>
    /// Gets the duration of the item.
    /// </summary>
    public TimeSpan Duration { get; init; }

    /// <summary>
    /// Gets the size of the item.
    /// </summary>
    public long? Size { get; init; }

    /// <summary>
    /// Gets the URL of the broadcaster's website for this item, if available.
    /// </summary>
    public string? WebsiteUrl { get; init; }

    /// <summary>
    /// Gets the language of this version, or null if MediathekView does not name it.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// Gets a value indicating whether this version is the original, not a dubbed one, or null if nobody says so.
    /// </summary>
    public bool? IsOriginal { get; init; }

    /// <summary>
    /// Gets a value indicating whether this version has an audio description, or null if MediathekView does not say so.
    /// </summary>
    public bool? HasAudiodescription { get; init; }

    /// <summary>
    /// Gets a value indicating whether this version has sign language, or null if MediathekView does not say so.
    /// </summary>
    public bool? HasSignLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether this version has clear language, or null if MediathekView does not say so.
    /// </summary>
    public bool? HasClearLanguage { get; init; }

    /// <summary>
    /// Gets the list of video URLs.
    /// </summary>
    public required IReadOnlyList<VideoUrlDto> VideoUrls { get; init; }

    /// <summary>
    /// Gets the list of subtitle URLs.
    /// </summary>
    public required IReadOnlyList<SubtitleUrlDto> SubtitleUrls { get; init; }

    /// <summary>
    /// Gets the entries of MediathekView this one was put in place of. What was downloaded from them is this version, too.
    /// </summary>
    public IReadOnlyList<ResultItemDto> Replaces { get; init; } = [];

    /// <summary>
    /// Gets the playlists that name the subtitles of this version, if its broadcaster was asked for it.
    /// </summary>
    public IReadOnlyList<string> SubtitlePlaylists { get; init; } = [];

    /// <summary>
    /// Gets the list of external IDs.
    /// </summary>
    public required IReadOnlyList<ExternalId> ExternalIds { get; init; }

    /// <summary>
    /// Gets an address that identifies the entry even if its ID changes.
    /// </summary>
    /// <returns>The address of the first video, empty if there is none.</returns>
    public string GetAddress() => VideoUrls.Select(video => video.Url).FirstOrDefault() ?? string.Empty;

    /// <summary>
    /// Retrieves the preferred subtitle URL based on type priority.
    /// </summary>
    /// <returns>The Subtitle.</returns>
    public SubtitleUrlDto? GetSubtitle()
    {
        int GetSortNumber(SubtitleType type)
        {
            // WebVTT is preferred as its better supported, then TTML, then others.
            return type switch
            {
                SubtitleType.WEBVTT => 1,
                SubtitleType.TTML => 2,
                _ => 3,
            };
        }

        return SubtitleUrls
            .OrderBy(s => GetSortNumber(s.Type))
            .FirstOrDefault();
    }

    /// <summary>
    /// Gets the video URL by specified quality. Defaults to quality 3 (HD).
    /// </summary>
    /// <param name="quality">The Target Quality.</param>
    /// <returns>The VideoURL.</returns>
    public VideoUrlDto? GetVideoByQuality(int quality = 3)
    {
        var video = VideoUrls.FirstOrDefault(v => v.Quality == quality);
        return video ?? VideoUrls.OrderByDescending(v => v.Quality).FirstOrDefault();
    }
}
