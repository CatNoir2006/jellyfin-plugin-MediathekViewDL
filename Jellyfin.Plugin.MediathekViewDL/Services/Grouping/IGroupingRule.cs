using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// A hint that several groups are the same episode or film.
/// </summary>
public interface IGroupingRule
{
    /// <summary>
    /// Gets a value indicating whether a trailer or an interview can have the same key as its episode. Then the title has to
    /// tell them apart.
    /// </summary>
    bool SharesKeyWithExtras => true;

    /// <summary>
    /// Gets what identifies the episode according to this rule. Groups with the same key are merged, unless
    /// they are different videos of the episode, see <see cref="VideoRole"/>.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <returns>The key, or null if the rule does not apply to the group.</returns>
    string? GetKey(EnrichedGroup group);
}
