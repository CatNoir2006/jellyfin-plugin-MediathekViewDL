using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// A value together with the source that provided it.
/// </summary>
/// <remarks>
/// No fact at all (null) means that no source said anything. A fact with the value null means that a source
/// said there is none, which overrides the number a lower source believes to have found.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
/// <param name="Value">The value.</param>
/// <param name="Source">The source.</param>
public sealed record Fact<T>(T Value, FactSource Source)
{
    /// <summary>
    /// Gets what other sources said instead, for the diagnosis.
    /// </summary>
    public IReadOnlyList<Fact<T>> Deviations { get; init; } = [];
}
