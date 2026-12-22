using System;
using System.Collections.Generic;
using System.Linq;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;

namespace MediathekView.Api.External;

/// <summary>
/// The search criteria the MediathekViewWeb API does not know. They are applied to its answer:
/// excluded terms and the range of broadcast dates.
/// </summary>
public static class LocalSearchFilter
{
    /// <summary>
    /// Removes the versions that do not match the query. A group is left out once none of its versions is left.
    /// </summary>
    /// <param name="groups">The groups returned by the API.</param>
    /// <param name="query">The query.</param>
    /// <returns>The matching groups in the same order.</returns>
    public static IReadOnlyList<ResultGroupDto> Apply(IReadOnlyList<ResultGroupDto> groups, ApiQueryDto query)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(query);

        var excludes = query.Queries.Where(q => q.IsExclude).ToList();

        return groups
            .Select(group => group with
            {
                Versions = group.Versions
                    .Where(version => IsInDateRange(version, query) && !excludes.Any(exclude => MatchesExclude(version, exclude)))
                    .ToList(),
            })
            .Where(group => group.Versions.Count > 0)
            .ToList();
    }

    private static bool IsInDateRange(ResultItemDto version, ApiQueryDto query)
    {
        // A missing limit is null, and a comparison with null is false.
        return !(version.Timestamp < query.MinBroadcastDate) && !(version.Timestamp > query.MaxBroadcastDate);
    }

    private static bool MatchesExclude(ResultItemDto version, QueryFieldsDto exclude)
    {
        if (string.IsNullOrWhiteSpace(exclude.Query))
        {
            return false;
        }

        foreach (var field in exclude.Fields)
        {
            var valueToSearch = field switch
            {
                QueryFieldType.Title => version.Title,
                QueryFieldType.Topic => version.Topic,
                QueryFieldType.Description => version.Description,
                QueryFieldType.Channel => version.Channel,
                _ => string.Empty
            };

            if (valueToSearch.Contains(exclude.Query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
