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

    /// <summary>
    /// The video of the episode is still loading or cannot be read, so nothing can be said about what fits to it.
    /// </summary>
    VideoNotReady,
}
