namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Identifies a group.
/// </summary>
/// <param name="Value">The key.</param>
/// <param name="Origin">Where the key comes from. Equal values of different origins are different keys.</param>
public sealed record GroupKey(string Value, GroupKeyOrigin Origin);
