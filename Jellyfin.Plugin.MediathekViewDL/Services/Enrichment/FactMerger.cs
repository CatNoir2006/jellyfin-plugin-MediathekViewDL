using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Merges what several sources say about the same thing.
/// </summary>
public static class FactMerger
{
    /// <summary>
    /// Merges two facts. The higher source wins, among equal sources the first fact. Another value of the
    /// other fact is kept in <see cref="Fact{T}.Deviations"/>.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="first">The first fact, or null if there is none.</param>
    /// <param name="second">The second fact, or null if there is none.</param>
    /// <returns>The merged fact, or null if there is none.</returns>
    public static Fact<T>? Merge<T>(Fact<T>? first, Fact<T>? second)
    {
        if (first is null || second is null)
        {
            return first ?? second;
        }

        var (winner, loser) = second.Source > first.Source ? (second, first) : (first, second);
        return winner with
        {
            Deviations = winner.Deviations
                .Append(loser with { Deviations = [] })
                .Concat(loser.Deviations)
                .Where(fact => !EqualityComparer<T>.Default.Equals(fact.Value, winner.Value))
                .DistinctBy(fact => (fact.Value, fact.Source))
                .ToList(),
        };
    }
}
