using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// What one or more sources found out from a single MediathekView entry.
/// </summary>
/// <param name="Episode">The facts that apply to the episode, whatever version of it.</param>
/// <param name="Version">The facts that apply to this version only.</param>
public sealed record EntryFacts(EpisodeFacts Episode, VersionFacts Version)
{
    /// <summary>
    /// Gets the facts of an entry nothing is known about.
    /// </summary>
    public static EntryFacts Empty { get; } = new(EpisodeFacts.Empty, VersionFacts.Empty);

    /// <summary>
    /// Adds the facts of another source.
    /// </summary>
    /// <param name="other">The other facts.</param>
    /// <returns>The merged facts.</returns>
    public EntryFacts MergeWith(EntryFacts other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new EntryFacts(Episode.MergeWith(other.Episode), Version.MergeWith(other.Version));
    }
}
