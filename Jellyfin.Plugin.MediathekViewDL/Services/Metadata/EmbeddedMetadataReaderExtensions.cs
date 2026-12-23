using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Extensions for <see cref="IEmbeddedMetadataReader"/>.
/// </summary>
public static class EmbeddedMetadataReaderExtensions
{
    private const string German = "deu";
    private const string Unknown = "und";

    /// <summary>
    /// Tells whether a file is a version in another language, although it has the name this version would get: the main video
    /// of an arte programme has no language in its name, and a German version can follow later.
    /// </summary>
    /// <param name="reader">The reader.</param>
    /// <param name="path">The file.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True only if the file exists and its language is known to be another one.</returns>
    public static async Task<bool> HasOtherLanguageAsync(this IEmbeddedMetadataReader reader, string path, PlannedVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(version);

        if (!File.Exists(path))
        {
            return false;
        }

        if (await reader.ReadAsync(path, cancellationToken).ConfigureAwait(false) is not { } metadata)
        {
            return false;
        }

        // arte's codes tell more than the languages: "VO", an original in an unknown language, is not French. That would be "VOF".
        if (ArteVersion.Parse(metadata.DownloadUrl) is { } existing
            && version.Entry.VideoUrls.Select(video => ArteVersion.Parse(video.Url)).FirstOrDefault(found => found is not null) is { } wanted)
        {
            return existing.Language != wanted.Language;
        }

        var language = version.Plan.Language;
        return metadata.Language is { Length: > 0 } known
            && known != language
            && (known is German || language is German || (known is not Unknown && language is not Unknown));
    }
}
