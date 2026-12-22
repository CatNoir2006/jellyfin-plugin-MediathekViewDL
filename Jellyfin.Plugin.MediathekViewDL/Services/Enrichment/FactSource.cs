namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Where a fact about an episode or one of its versions comes from. The higher value wins.
/// </summary>
public enum FactSource
{
    /// <summary>
    /// Read from the title and topic of the entry.
    /// </summary>
    Title = 0,

    /// <summary>
    /// Read from an address of the entry.
    /// </summary>
    Url = 1,

    /// <summary>
    /// Provided by the API of a broadcaster.
    /// </summary>
    ExternalApi = 2,

    /// <summary>
    /// Provided by MediathekView as a field of its own.
    /// </summary>
    MediathekView = 3,
}
