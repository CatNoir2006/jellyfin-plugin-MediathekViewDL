namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// How a file got into the download history.
/// </summary>
public enum HistoryFileOrigin
{
    /// <summary>
    /// The plugin downloaded it.
    /// </summary>
    Downloaded,

    /// <summary>
    /// It already was in the library.
    /// </summary>
    Library,

    /// <summary>
    /// There is no file, or no longer: another version with the same soundtrack or another address was taken instead. This one
    /// must not be downloaded later.
    /// </summary>
    Replaced,
}
