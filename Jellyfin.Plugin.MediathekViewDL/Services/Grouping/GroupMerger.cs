using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

/// <inheritdoc />
public class GroupMerger : IGroupMerger
{
    private readonly IReadOnlyList<IGroupingRule> _rules;
    private readonly ILogger<GroupMerger> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="GroupMerger"/> class.
    /// </summary>
    /// <param name="rules">The rules.</param>
    /// <param name="logger">The logger.</param>
    public GroupMerger(IEnumerable<IGroupingRule> rules, ILogger<GroupMerger> logger)
    {
        _rules = rules.ToList();
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<EnrichedGroup> Merge(IReadOnlyList<EnrichedGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        // For every group another one it belongs to, or itself. Rules can chain: one connects the first group
        // with the second, another the second with the third, and all three are the same episode.
        var links = Enumerable.Range(0, groups.Count).ToArray();
        foreach (var rule in _rules)
        {
            var known = new Dictionary<(string Key, VideoRole? Role), int>();
            for (var i = 0; i < groups.Count; i++)
            {
                // A trailer has the same key as its episode, but is no version of it.
                var role = rule.SharesKeyWithExtras ? groups[i].Episode.Role : null;
                if (rule.GetKey(groups[i]) is { } key && !known.TryAdd((key, role), i))
                {
                    links[FollowLinks(links, i)] = FollowLinks(links, known[(key, role)]);
                }
            }
        }

        return Enumerable.Range(0, groups.Count)
            .GroupBy(i => FollowLinks(links, i), i => groups[i])
            .Select(parts => MergeParts(parts.ToList()))
            .ToList();
    }

    private static int FollowLinks(int[] links, int index)
    {
        while (links[index] != index)
        {
            index = links[index];
        }

        return index;
    }

    private EnrichedGroup MergeParts(List<EnrichedGroup> parts)
    {
        if (parts.Count == 1)
        {
            return parts[0];
        }

        // The first part names the episode: the German page of arte, if there is one, and there the shortest title. The
        // others are the same with "(mit Untertitel)" or "(Originalversion)" at the end.
        var merged = parts
            .OrderBy(part => ArteEpisodeUrl.GetPageRank(part.Versions[0].Entry.WebsiteUrl), StringComparer.Ordinal)
            .ThenBy(part => part.ArteProgramme is null ? 0 : part.Versions[0].Entry.Title.Length)
            .Aggregate((first, second) => first.MergeWith(second));
        _logger.LogDebug("Merged {Count} groups into '{Title}' ({Key}).", parts.Count, merged.Episode.Title?.Value, merged.Key);
        return merged;
    }
}
