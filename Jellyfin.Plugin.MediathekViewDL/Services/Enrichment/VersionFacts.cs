using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// What is known about one version of an episode or film.
/// </summary>
public sealed record VersionFacts
{
    /// <summary>
    /// Gets the facts of a version nothing is known about.
    /// </summary>
    public static VersionFacts Empty { get; } = new();

    /// <summary>
    /// Gets the 3-letter ISO code of the language, "und" for an original version in an unknown language.
    /// </summary>
    public Fact<string>? Language { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has an audio description.
    /// </summary>
    public Fact<bool>? HasAudiodescription { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has sign language.
    /// </summary>
    public Fact<bool>? HasSignLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has clear language.
    /// </summary>
    public Fact<bool>? HasClearLanguage { get; init; }

    /// <summary>
    /// Adds the facts of another source, see <see cref="FactMerger.Merge{T}"/>.
    /// </summary>
    /// <param name="other">The other facts.</param>
    /// <returns>The merged facts.</returns>
    public VersionFacts MergeWith(VersionFacts other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new VersionFacts
        {
            Language = FactMerger.Merge(Language, other.Language),
            HasAudiodescription = FactMerger.Merge(HasAudiodescription, other.HasAudiodescription),
            HasSignLanguage = FactMerger.Merge(HasSignLanguage, other.HasSignLanguage),
            HasClearLanguage = FactMerger.Merge(HasClearLanguage, other.HasClearLanguage),
        };
    }
}
