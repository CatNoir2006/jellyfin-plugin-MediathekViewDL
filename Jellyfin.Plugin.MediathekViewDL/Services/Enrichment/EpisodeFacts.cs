using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// What is known about an episode or film, whatever version of it. Independent of any subscription.
/// </summary>
public sealed record EpisodeFacts
{
    /// <summary>
    /// Gets the facts of an episode nothing is known about.
    /// </summary>
    public static EpisodeFacts Empty { get; } = new();

    /// <summary>
    /// Gets the name of the series.
    /// </summary>
    public Fact<string>? SeriesName { get; init; }

    /// <summary>
    /// Gets the title without series name, numbers and the features of the version.
    /// </summary>
    public Fact<string>? Title { get; init; }

    /// <summary>
    /// Gets the season number.
    /// </summary>
    public Fact<int?>? SeasonNumber { get; init; }

    /// <summary>
    /// Gets the episode number within the season.
    /// </summary>
    public Fact<int?>? EpisodeNumber { get; init; }

    /// <summary>
    /// Gets the episode number counted through all seasons.
    /// </summary>
    public Fact<int?>? AbsoluteEpisodeNumber { get; init; }

    /// <summary>
    /// Gets the part, if the broadcaster shows one episode as several videos.
    /// </summary>
    public Fact<int?>? PartNumber { get; init; }

    /// <summary>
    /// Gets a value indicating whether this is an episode of a series.
    /// </summary>
    public Fact<bool>? IsEpisode { get; init; }

    /// <summary>
    /// Gets a value indicating whether this is a film.
    /// </summary>
    public Fact<bool>? IsMovie { get; init; }

    /// <summary>
    /// Gets a value indicating whether this is a trailer.
    /// </summary>
    public Fact<bool>? IsTrailer { get; init; }

    /// <summary>
    /// Gets a value indicating whether this is an interview.
    /// </summary>
    public Fact<bool>? IsInterview { get; init; }

    /// <summary>
    /// Gets which video of the episode this is. Facts of different roles must not be merged.
    /// </summary>
    public VideoRole Role => new(
        IsTrailer?.Value == true ? VideoKind.Trailer : IsInterview?.Value == true ? VideoKind.Interview : VideoKind.Programme,
        PartNumber?.Value);

    private bool HasSeasonAndEpisode => SeasonNumber?.Value is not null && EpisodeNumber?.Value is not null;

    /// <summary>
    /// Adds the facts of another source or version, see <see cref="FactMerger.Merge{T}"/>.
    /// </summary>
    /// <param name="other">The other facts.</param>
    /// <returns>The merged facts.</returns>
    public EpisodeFacts MergeWith(EpisodeFacts other)
    {
        ArgumentNullException.ThrowIfNull(other);

        // Among equal sources the first one wins, but "S02/E05" beats a mere "Staffel 3": taken one by one,
        // the numbers would become S03E05, which nobody said.
        var (first, second) = other.HasSeasonAndEpisode && !HasSeasonAndEpisode ? (other, this) : (this, other);

        return new EpisodeFacts
        {
            SeriesName = FactMerger.Merge(SeriesName, other.SeriesName),
            Title = FactMerger.Merge(Title, other.Title),
            SeasonNumber = FactMerger.Merge(first.SeasonNumber, second.SeasonNumber),
            EpisodeNumber = FactMerger.Merge(first.EpisodeNumber, second.EpisodeNumber),
            AbsoluteEpisodeNumber = FactMerger.Merge(AbsoluteEpisodeNumber, other.AbsoluteEpisodeNumber),
            PartNumber = FactMerger.Merge(PartNumber, other.PartNumber),
            IsEpisode = FactMerger.Merge(IsEpisode, other.IsEpisode),
            IsMovie = FactMerger.Merge(IsMovie, other.IsMovie),
            IsTrailer = FactMerger.Merge(IsTrailer, other.IsTrailer),
            IsInterview = FactMerger.Merge(IsInterview, other.IsInterview),
        };
    }

    /// <summary>
    /// Takes over season and episode of the same episode in another language, if these facts have none. Everything else
    /// stays: the title is another one there, and a number in it can mean something else.
    /// </summary>
    /// <param name="other">The facts in the other language.</param>
    /// <returns>The completed facts.</returns>
    public EpisodeFacts CompleteWith(EpisodeFacts other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return HasSeasonAndEpisode || !other.HasSeasonAndEpisode
            ? this
            : this with
            {
                SeasonNumber = other.SeasonNumber,
                EpisodeNumber = other.EpisodeNumber,
                AbsoluteEpisodeNumber = other.AbsoluteEpisodeNumber,
                IsEpisode = other.IsEpisode,
            };
    }
}
