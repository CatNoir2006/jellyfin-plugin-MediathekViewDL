using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Reads what arte's addresses tell: season and episode from the one of the page, see <see cref="ArteEpisodeUrl"/>,
/// and the languages from the one of the video, see <see cref="ArteVersion"/>.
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

        return Task.FromResult(ArteEpisodeUrl.GetProgramme(context.Entry.WebsiteUrl) is null
            ? null
            : new EntryFacts(GetEpisode(context), GetVersion(context.Entry)));
    }

    private EpisodeFacts GetEpisode(EnrichmentContext context)
    {
        // The address only fills in what the title lacks: "Die Reise (S02/E03)" stays S02E03.
        var known = context.Known.Episode;
        var isNumbered = known.SeasonNumber?.Value is not null && known.EpisodeNumber?.Value is not null;
        var title = known.Title?.Value ?? context.Entry.Title;
        if (isNumbered
            || (!ArteEpisodeUrl.TryParse(context.Entry.WebsiteUrl, out var season, out var episode) && !ArteEpisodeUrl.TryParseTitle(title, out season, out episode)))
        {
            return EpisodeFacts.Empty;
        }

        // arte lists all its series under one topic ("Fernsehfilme und Serien - Serien"). Used as the folder,
        // S01E01 of one series would be the same episode as S01E01 of the next one.
        title = ArteEpisodeUrl.RemoveSeason(title);
        var seriesName = ArteEpisodeUrl.GetSeriesName(title);
        var titleWithoutCounter = ArteEpisodeUrl.RemoveEpisodeCounter(title);
        return new EpisodeFacts
        {
            SeriesName = seriesName is null ? null : new Fact<string>(seriesName, Source),
            Title = new Fact<string>(titleWithoutCounter.Length > 0 ? titleWithoutCounter : context.SeriesName ?? context.Entry.Topic, Source),
            SeasonNumber = new Fact<int?>(season, Source),
            EpisodeNumber = new Fact<int?>(episode, Source),

            // What looks like an absolute number in the title counts within the season.
            AbsoluteEpisodeNumber = new Fact<int?>(null, Source),
            IsEpisode = new Fact<bool>(true, Source),
        };
    }

    private VersionFacts GetVersion(ResultItemDto entry)
    {
        var version = entry.VideoUrls.Select(video => ArteVersion.Parse(video.Url)).FirstOrDefault(found => found is not null);
        return version is null
            ? VersionFacts.Empty
            : new VersionFacts
            {
                Language = new Fact<string>(version.Language, Source),
                SubtitleLanguage = version.SubtitleLanguage is null ? null : new Fact<string>(version.SubtitleLanguage, Source),
                IsOriginal = new Fact<bool>(version.IsOriginal, Source),
                HasAudiodescription = new Fact<bool>(version.HasAudioDescription, Source),
            };
    }
}
