using System;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models.Enums;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Takes over the fields MediathekView provides on its own. All of them are still empty today, see
/// <see cref="MediathekView.Api.Models.ResultGroupDto"/>.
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
        var facts = new EntryFacts(
            new EpisodeFacts
            {
                SeasonNumber = Number(group.SeasonNumber),

                // The number of a trailer is that of the episode it advertises. It must not take its place.
                EpisodeNumber = isTrailer ? new Fact<int?>(null, Source) : Number(group.EpisodeNumber),
                IsEpisode = group.Type is null or ResultGroupType.Interview ? null : Flag(group.Type == ResultGroupType.Episode),
                IsTrailer = group.Type is null ? null : Flag(isTrailer),
                IsInterview = group.Type is null ? null : Flag(group.Type == ResultGroupType.Interview),
            },
            new VersionFacts
            {
                Language = string.IsNullOrWhiteSpace(entry.Language) ? null : new Fact<string>(entry.Language, Source),
                HasAudiodescription = Flag(entry.HasAudiodescription),
                HasSignLanguage = Flag(entry.HasSignLanguage),
                HasClearLanguage = Flag(entry.HasClearLanguage),
            });
        return Task.FromResult<EntryFacts?>(facts);
    }

    private Fact<int?>? Number(int? number) => number is null ? null : new Fact<int?>(number, Source);

    private Fact<bool>? Flag(bool? value) => value is { } known ? new Fact<bool>(known, Source) : null;
}
