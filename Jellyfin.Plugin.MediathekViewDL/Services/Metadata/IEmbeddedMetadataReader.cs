using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Reads the <see cref="MediaMetadata"/> that the plugin embeds into downloaded files
/// (matroska tag <c>MediathekViewDL</c> or the comment line in .strm files).
/// </summary>
public interface IEmbeddedMetadataReader
{
    /// <summary>
    /// Reads the embedded metadata of the given file.
    /// </summary>
    /// <param name="path">The path of the media file (.mkv, .mka or .strm).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The embedded metadata, or <c>null</c> if the file does not contain any or could not be read.</returns>
    Task<MediaMetadata?> ReadAsync(string? path, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the embedded metadata like <see cref="ReadAsync"/>, for decisions that are not made again: they have to wait if the
    /// file cannot be read.
    /// </summary>
    /// <param name="path">The path of the media file (.mkv, .mka or .strm).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The embedded metadata, or that the file could not be read.</returns>
    Task<EmbeddedMetadata> TryReadAsync(string? path, CancellationToken cancellationToken);
}
