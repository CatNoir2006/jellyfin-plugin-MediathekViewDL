using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// A version of a programme as one of arte's language pages offers it.
/// </summary>
/// <param name="Code">arte's code of the version, e.g. "VOF-STE[ITA]".</param>
/// <param name="Language">The 3-letter ISO code of the soundtrack, "und" if arte does not name it either.</param>
/// <param name="VideoUrl">The address of the playlist with only this version.</param>
/// <param name="PagePlaylistUrl">The address of the playlist the page plays: with all versions of this cut and all subtitles.</param>
/// <param name="Page">The language of the page, "de" or "fr".</param>
/// <param name="PageUrl">The address of the page.</param>
/// <param name="Title">The title on the page.</param>
/// <param name="Subtitle">The second line of the title on the page, if there is one. Often only this one names the episode.</param>
/// <param name="Description">The description on the page, if there is one.</param>
/// <param name="Duration">The duration, zero if it is unknown.</param>
public sealed record ArteProgrammeVersion(
    string Code,
    string Language,
    string VideoUrl,
    string PagePlaylistUrl,
    string Page,
    string PageUrl,
    string Title,
    string? Subtitle,
    string? Description,
    TimeSpan Duration)
{
    /// <summary>
    /// Gets the German page if it does not have a video yet, null otherwise. Its title is already the one the German version will
    /// have. If the first video had another name, it would be loaded twice.
    /// </summary>
    public ArtePage? GermanPage { get; init; }
}
