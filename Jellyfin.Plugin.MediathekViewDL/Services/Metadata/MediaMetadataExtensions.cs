using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Extensions for <see cref="MediaMetadata"/>.
/// </summary>
public static class MediaMetadataExtensions
{
    private const string German = "deu";
    private const string Unknown = "und";

    /// <summary>
    /// Tells whether a file has the soundtrack of a version. The name does not say it: the main video of an arte programme has no
    /// language in its name, whatever it is. And what the file says of its soundtrack comes from the broadcaster, who calls
    /// some German ones English.
    /// </summary>
    /// <param name="metadata">What the plugin noted in the file.</param>
    /// <param name="version">The version.</param>
    /// <returns>Null if it is unknown.</returns>
    public static bool? HasLanguageOf(this MediaMetadata metadata, PlannedVersion version)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(version);
        return HasLanguage(metadata, version.Entry.VideoUrls.Select(video => video.Url), version.Plan.Language);
    }

    /// <summary>
    /// Tells whether two files have the same soundtrack.
    /// </summary>
    /// <param name="metadata">What the plugin noted in the file.</param>
    /// <param name="other">What it notes in the other one.</param>
    /// <returns>Null if it is unknown.</returns>
    public static bool? HasLanguageOf(this MediaMetadata metadata, MediaMetadata other)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(other);
        return other.Language is { Length: > 0 } language ? HasLanguage(metadata, [other.DownloadUrl], language) : null;
    }

    private static bool? HasLanguage(MediaMetadata metadata, IEnumerable<string> urls, string language)
    {
        // arte's codes tell more than the languages: "VO", an original in an unknown language, is not French. That would be "VOF".
        if (ArteVersion.Parse(metadata.DownloadUrl) is { } existing && urls.Select(ArteVersion.Parse).FirstOrDefault(found => found is not null) is { } wanted)
        {
            return existing.Language == wanted.Language;
        }

        if (metadata.Language is not { Length: > 0 } known)
        {
            return null;
        }

        // An original in an unknown language can be any but German.
        return known == language ? true
            : known is German || language is German || (known is not Unknown && language is not Unknown) ? false
            : null;
    }
}
