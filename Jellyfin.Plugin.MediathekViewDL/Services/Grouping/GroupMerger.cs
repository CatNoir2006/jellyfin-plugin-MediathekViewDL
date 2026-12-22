using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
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
            var known = new Dictionary<(string Key, VideoRole Role), int>();
            for (var i = 0; i < groups.Count; i++)
            {
                // A trailer has the same key as its episode, but is no version of it.
                if (rule.GetKey(groups[i]) is { } key && !known.TryAdd((key, groups[i].Episode.Role), i))
                {
                    links[FollowLinks(links, i)] = FollowLinks(links, known[(key, groups[i].Episode.Role)]);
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

        var merged = parts.Aggregate((first, second) => first.MergeWith(second));
        _logger.LogDebug("Merged {Count} groups into '{Title}' ({Key}).", parts.Count, merged.Episode.Title?.Value, merged.Key);
        return merged;
    }
}
