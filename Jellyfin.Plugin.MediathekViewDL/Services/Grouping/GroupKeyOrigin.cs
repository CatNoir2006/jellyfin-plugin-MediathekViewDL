namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Where the key of a group comes from.
/// </summary>
public enum GroupKeyOrigin
{
    /// <summary>
    /// The plugin made it up, because MediathekView did not group the entry.
    /// </summary>
    Derived,

    /// <summary>
    /// It is the ID MediathekView gave the group.
    /// </summary>
    MediathekView,

    /// <summary>
    /// It is the number arte gave the programme. All languages share it.
    /// </summary>
    Arte,
}
