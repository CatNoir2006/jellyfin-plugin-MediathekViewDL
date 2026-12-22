using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Merges what MediathekView itself put into one group, for example when it is spread over two result pages.
/// </summary>
public class MediathekViewGroupingRule : IGroupingRule
{
    /// <inheritdoc />
    public string? GetKey(EnrichedGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        return string.IsNullOrWhiteSpace(group.GroupId) ? null : group.GroupId;
    }
}
