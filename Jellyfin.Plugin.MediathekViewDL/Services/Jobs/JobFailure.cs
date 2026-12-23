namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// Why no job could be created.
/// </summary>
public enum JobFailure
{
    /// <summary>
    /// No folder is configured for this kind of video.
    /// </summary>
    NoPath,

    /// <summary>
    /// No video address matches the quality settings.
    /// </summary>
    NoVideoUrl,
}
