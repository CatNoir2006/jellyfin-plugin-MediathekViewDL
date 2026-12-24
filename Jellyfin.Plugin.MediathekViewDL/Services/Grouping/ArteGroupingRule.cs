using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <summary>
/// Merges the versions of an arte programme. MediathekView lists each language on its own, with its own title and
/// topic, but arte's number of the programme is the same.
/// </summary>
public class ArteGroupingRule : IGroupingRule
{
    /// <inheritdoc />
    /// <remarks>
    /// A trailer has a number of its own. And the title tells the role only in German: "Interview mit ..." is "Rencontre avec ..."
    /// in French.
    /// </remarks>
    public bool SharesKeyWithExtras => false;

    /// <inheritdoc />
    public string? GetKey(EnrichedGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        return group.ArteProgramme;
    }
}
