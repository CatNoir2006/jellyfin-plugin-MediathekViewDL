namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <summary>
/// Where a version already exists.
/// </summary>
public enum ExistenceReason
{
    /// <summary>
    /// The subscription processed it before.
    /// </summary>
    History,

    /// <summary>
    /// A file in the library has it.
    /// </summary>
    Library,

    /// <summary>
    /// Another entry has the same soundtrack, it only differs in the subtitles.
    /// </summary>
    SameSoundtrack,

    /// <summary>
    /// A file of the episode cannot be read now, so it is unknown which versions exist.
    /// </summary>
    Unreadable,
}
