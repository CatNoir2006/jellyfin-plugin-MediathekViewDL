using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Reads season and episode from arte's page address, see <see cref="ArteEpisodeUrl"/>.
/// </summary>
/// <remarks>
/// MediathekView drops the season from arte's series titles ("... - (1/8)" for every season); the address
/// still has it ("...-staffel-3-1-8/"). Without it all seasons of an episode were written to the same file.
/// </remarks>
public class ArteUrlEnricher : IEnricher
{
    /// <inheritdoc />
    public FactSource Source => FactSource.Url;

    /// <inheritdoc />
    public Task<EntryFacts?> EnrichAsync(EnrichmentContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The address only fills in what the title lacks: "Die Reise (S02/E03)" stays S02E03.
        var known = context.Known.Episode;
        var isNumbered = known.SeasonNumber?.Value is not null && known.EpisodeNumber?.Value is not null;
        if (isNumbered || !ArteEpisodeUrl.TryParse(context.Entry.WebsiteUrl, out var season, out var episode))
        {
            return Task.FromResult<EntryFacts?>(null);
        }

        // arte lists all its series under one topic ("Fernsehfilme und Serien - Serien"). Used as the folder,
        // S01E01 of one series would be the same episode as S01E01 of the next one.
        var title = known.Title?.Value ?? context.Entry.Title;
        var seriesName = ArteEpisodeUrl.GetSeriesName(title);
        var titleWithoutCounter = ArteEpisodeUrl.RemoveEpisodeCounter(title);

        var facts = new EpisodeFacts
        {
            SeriesName = seriesName is null ? null : new Fact<string>(seriesName, Source),
            Title = new Fact<string>(titleWithoutCounter.Length > 0 ? titleWithoutCounter : context.SeriesName ?? context.Entry.Topic, Source),
            SeasonNumber = new Fact<int?>(season, Source),
            EpisodeNumber = new Fact<int?>(episode, Source),

            // What looks like an absolute number in the title counts within the season.
            AbsoluteEpisodeNumber = new Fact<int?>(null, Source),
            IsEpisode = new Fact<bool>(true, Source),
        };
        return Task.FromResult<EntryFacts?>(new EntryFacts(facts, VersionFacts.Empty));
    }
}
