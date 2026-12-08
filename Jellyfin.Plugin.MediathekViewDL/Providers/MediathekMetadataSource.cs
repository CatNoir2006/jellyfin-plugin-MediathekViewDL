namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// The source a <see cref="MediathekItemMetadata"/> was resolved from.
/// </summary>
public enum MediathekMetadataSource
{
    /// <summary>
    /// Looked up by ID from the MediathekViewWeb API (ID from the download history, the item's provider IDs or the embedded metadata).
    /// </summary>
    ApiById,

    /// <summary>
    /// Read from the metadata embedded into the downloaded file.
    /// </summary>
    Embedded,

    /// <summary>
    /// Found by searching the MediathekViewWeb API.
    /// </summary>
    Search,
}
