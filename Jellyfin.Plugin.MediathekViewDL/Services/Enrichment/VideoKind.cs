namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// What a video is to the episode or film it belongs to.
/// </summary>
public enum VideoKind
{
    /// <summary>
    /// The episode or film itself, or anything that is not recognized as one of the others.
    /// </summary>
    Programme,

    /// <summary>
    /// A trailer for it.
    /// </summary>
    Trailer,

    /// <summary>
    /// An interview about it.
    /// </summary>
    Interview,
}
