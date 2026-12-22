using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Merges the groups that are the same episode or film. A group is never split up.
/// </summary>
public interface IGroupMerger
{
    /// <summary>
    /// Merges the groups that at least one rule considers the same.
    /// </summary>
    /// <param name="groups">The groups.</param>
    /// <returns>The merged groups, each in the place of its first part.</returns>
    IReadOnlyList<EnrichedGroup> Merge(IReadOnlyList<EnrichedGroup> groups);
}
