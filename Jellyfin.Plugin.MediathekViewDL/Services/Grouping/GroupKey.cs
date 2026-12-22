using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Identifies a group.
/// </summary>
/// <param name="Value">The key.</param>
/// <param name="Origin">Where the key comes from. Equal values of different origins are different keys.</param>
/// <param name="Role">Which video of the episode it is. An episode and its trailer can have the same ID.</param>
public sealed record GroupKey(string Value, GroupKeyOrigin Origin, VideoRole Role);
