namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// What a video is saved as. It decides on the folder.
/// </summary>
public enum PlanKind
{
    /// <summary>
    /// An episode of the series.
    /// </summary>
    Episode,

    /// <summary>
    /// A video with a folder of its own. Everything that is no episode, unless the subscription wants extras.
    /// </summary>
    Movie,

    /// <summary>
    /// A trailer among the extras of the series.
    /// </summary>
    Trailer,

    /// <summary>
    /// An interview among the extras of the series.
    /// </summary>
    Interview,

    /// <summary>
    /// Any other extra of the series.
    /// </summary>
    Extra,
}
