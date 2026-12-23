using MediathekView.Api.Models;

namespace MediathekView.Api.Models.ResourceItem;

/// <summary>
/// Data transfer object for subtitle URLs.
/// </summary>
public record SubtitleUrlDto : ResourceBaseItem
{
    /// <summary>
    /// Gets the type of the subtitle.
    /// </summary>
    public SubtitleType Type { get; init; }

    /// <summary>
    /// Gets what the subtitle is for. MediathekView does not say it, there it is always a full one.
    /// </summary>
    public SubtitleKind Kind { get; init; }
}
