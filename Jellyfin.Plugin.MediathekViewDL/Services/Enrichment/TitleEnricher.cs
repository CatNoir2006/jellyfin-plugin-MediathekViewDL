using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Reads title and topic of an entry. This always finds a title, so it is the fallback for all other sources.
/// </summary>
public class TitleEnricher : IEnricher
{
    private readonly IVideoParser _videoParser;

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleEnricher"/> class.
    /// </summary>
    /// <param name="videoParser">The video parser.</param>
    public TitleEnricher(IVideoParser videoParser)
    {
        _videoParser = videoParser;
    }

    /// <inheritdoc />
    public FactSource Source => FactSource.Title;

    /// <inheritdoc />
    public Task<EntryFacts?> EnrichAsync(EnrichmentContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var info = _videoParser.ParseVideoInfo(context.SeriesName ?? context.Entry.Topic, context.Entry.Title);
        if (info is null)
        {
            return Task.FromResult<EntryFacts?>(null);
        }

        return Task.FromResult<EntryFacts?>(new EntryFacts(
            new EpisodeFacts
            {
                SeriesName = Fact(context.Entry.Topic ?? string.Empty),
                Title = Fact(info.Title),
                SeasonNumber = Number(info.SeasonNumber),
                EpisodeNumber = Number(info.EpisodeNumber),
                AbsoluteEpisodeNumber = Number(info.AbsoluteEpisodeNumber),
                PartNumber = Number(info.PartNumber),
                IsEpisode = Flag(info.IsShow),
                IsTrailer = Flag(info.IsTrailer),
                IsInterview = Flag(info.IsInterview),
            },
            new VersionFacts
            {
                // The parser answers "deu" if the title does not name a language.
                Language = info.Language == "deu" ? null : Fact(info.Language),
                HasAudiodescription = Flag(info.HasAudiodescription),
                HasSignLanguage = Flag(info.HasSignLanguage),
                HasClearLanguage = Flag(info.HasClearLanguage),
            }));
    }

    private static Fact<T> Fact<T>(T value) => new(value, FactSource.Title);

    private static Fact<int?>? Number(int? number) => number is null ? null : Fact(number);

    // A title that does not mention a trailer does not say that it is none.
    private static Fact<bool>? Flag(bool isMentioned) => isMentioned ? Fact(true) : null;
}
