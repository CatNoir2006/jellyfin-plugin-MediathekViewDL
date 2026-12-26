namespace Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;

/// <summary>
/// Options for the pictures of the broadcasters. Whether to use them is set for each library, like for all providers of Jellyfin.
/// </summary>
public record PictureOptions
{
    /// <summary>
    /// Gets how many pixels the longer side may have at most, or null for the largest there is.
    /// </summary>
    public int? MaxSize { get; init; }
}
