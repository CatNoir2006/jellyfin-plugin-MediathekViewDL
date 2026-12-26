using System;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models.Enums;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Takes over the fields MediathekView provides on its own. All of them are still empty today, see
/// <see cref="MediathekView.Api.Models.ResultGroupDto"/>. If a broadcaster was asked, they have its answer.
/// </summary>
public class MediathekViewEnricher : IEnricher
{
    /// <inheritdoc />
    public FactSource Source => FactSource.MediathekView;

    /// <inheritdoc />
    public Task<EntryFacts?> EnrichAsync(EnrichmentContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var group = context.Group;
        var entry = context.Entry;
        var isTrailer = group.Type == ResultGroupType.Trailer;

        // "Rotkäppchen (1962)" is no episode 1962, and "Making-of (S01/E05)" not the fifth one. But the number tells it from others
        // of that name, so it stays in the title.
        var isNoEpisode = group.Type is ResultGroupType.Movie or ResultGroupType.Extra or ResultGroupType.Trailer;
        var known = context.Known.Episode;
        var isNumberInTitle = isNoEpisode && (known.EpisodeNumber?.Value ?? known.AbsoluteEpisodeNumber?.Value) is not null;
        var facts = new EntryFacts(
            new EpisodeFacts
            {
                Title = isNumberInTitle ? new Fact<string>(entry.Title, Source) : null,
                SeasonNumber = Number(group.SeasonNumber),

                // The number of a trailer is that of the episode it advertises. It must not take its place.
                EpisodeNumber = isTrailer || (isNoEpisode && group.EpisodeNumber is null) ? new Fact<int?>(null, Source) : Number(group.EpisodeNumber),
                AbsoluteEpisodeNumber = isNoEpisode ? new Fact<int?>(null, Source) : null,
                IsEpisode = group.Type is null or ResultGroupType.Interview ? null : Flag(group.Type == ResultGroupType.Episode),
                IsMovie = group.Type is null ? null : Flag(group.Type == ResultGroupType.Movie),
                IsTrailer = group.Type is null ? null : Flag(isTrailer),

                // An interview is an extra, too, and then only the title says what kind of.
                IsInterview = group.Type is null or ResultGroupType.Extra ? null : Flag(group.Type == ResultGroupType.Interview),
            },
            new VersionFacts
            {
                Language = string.IsNullOrWhiteSpace(entry.Language) ? null : new Fact<string>(entry.Language, Source),
                IsOriginal = Flag(entry.IsOriginal),
                HasAudiodescription = Flag(entry.HasAudiodescription),
                HasSignLanguage = Flag(entry.HasSignLanguage),
                HasClearLanguage = Flag(entry.HasClearLanguage),
            });
        return Task.FromResult<EntryFacts?>(facts);
    }

    private Fact<int?>? Number(int? number) => number is null ? null : new Fact<int?>(number, Source);

    private Fact<bool>? Flag(bool? value) => value is { } known ? new Fact<bool>(known, Source) : null;
}
