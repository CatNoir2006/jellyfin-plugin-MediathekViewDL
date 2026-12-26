using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Ard;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Ard;

/// <summary>
/// Gets the versions of programmes from the ARD Mediathek.
/// </summary>
/// <remarks>
/// MediathekView lists every version by itself, and some not at all. The page of the programme has them all, with the language of
/// the original, and it says whether it is a trailer or another extra. So there is one group with everything that belongs together.
/// </remarks>
public class ArdVersionFinder : VersionFinder<ArdProgramme>
{
    private const string German = "deu";
    private const string Unknown = "und";

    private readonly IArdClient _ardClient;
    private readonly IVideoParser _videoParser;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArdVersionFinder"/> class.
    /// </summary>
    /// <param name="ardClient">The client for the ARD.</param>
    /// <param name="videoParser">Reads from the title which version an entry of MediathekView is.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    public ArdVersionFinder(IArdClient ardClient, IVideoParser videoParser, IMemoryCache cache, ILogger<ArdVersionFinder> logger, TimeProvider? timeProvider = null)
        : base(cache, logger, timeProvider)
    {
        _ardClient = ardClient;
        _videoParser = videoParser;
    }

    /// <inheritdoc />
    public override string Broadcaster => "ARD";

    /// <inheritdoc />
    protected override string IdPrefix => "ard:";

    /// <summary>
    /// Gets how many programmes the ARD is asked about in one run. It has more of them than arte, and one short request is enough.
    /// </summary>
    protected override int MaxProgrammes => 1000;

    /// <inheritdoc />
    public override bool IsWanted(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SearchArdVersions == true;
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ArdPageUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<ArdProgramme>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken)
    {
        if (await _ardClient.GetProgrammeAsync(programme, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            return null;
        }

        // Some versions have a page apart from the others, "Platt gemacht (klare Sprache)". Only its title says so: to the player
        // it is the normal sound, and the type is that of an extra. MediathekView's entry is right.
        return answer.Versions.Count == 0 || GetKind(null, answer.Title) != VersionKind.Normal ? [] : [answer];
    }

    /// <inheritdoc />
    protected override IEnumerable<ResultGroupDto> CreateGroups(string programme, IReadOnlyDictionary<string, IReadOnlyList<ArdProgramme>> answers, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(answers);

        var answer = answers[programme][0];
        var former = listed.ToLookup(entry => FindVersion(entry, answer.Versions));
        var normal = answer.Versions.Where(version => GetKind(version) == VersionKind.Normal).SelectMany(version => former[version]).FirstOrDefault();

        // They all go by one name and time, or Jellyfin would not know that they belong together.
        var main = (normal ?? listed[0]) with
        {
            Title = normal?.Title ?? answer.Title,
            WebsiteUrl = normal?.WebsiteUrl ?? ArdPageUrl.GetAddress(programme),
        };
        var versions = answer.Versions
            .OrderBy(version => GetKind(version) != VersionKind.Normal)
            .Select(version => CreateEntry(programme, version, answer, main, former[version].ToList()))
            .ToList();

        // A version the ARD does not offer any more, but MediathekView still lists.
        foreach (var entry in former[null])
        {
            var kind = GetKind(entry.Topic, entry.Title);
            versions.Add(entry with
            {
                Title = main.Title,
                Timestamp = main.Timestamp,
                WebsiteUrl = main.WebsiteUrl,
                Language = kind.IsOriginal ? Unknown : German,
                IsOriginal = kind.IsOriginal ? true : null,
                HasAudiodescription = kind.HasAudioDescription,
                HasSignLanguage = kind.HasSignLanguage,
                HasClearLanguage = kind.HasClearLanguage,
            });
        }

        // "Folge 6: Verloren" is S01E06 if there is no other season. A larger number is a year.
        int? number = _videoParser.ParseVideoInfo(main.Topic, main.Title) is { HasSeasonEpisodeNumbering: false, AbsoluteEpisodeNumber: < 1000 and var absolute } ? absolute : null;
        var isInOnlySeason = answer is { Type: null, OnlySeason: not null } && number is not null;
        yield return new ResultGroupDto
        {
            Type = answer.Type,
            SeasonNumber = isInOnlySeason ? answer.OnlySeason : null,
            EpisodeNumber = isInOnlySeason ? number : null,
            Versions = versions,
        };
    }

    private ResultItemDto CreateEntry(string programme, ArdVersion version, ArdProgramme answer, ResultItemDto main, List<ResultItemDto> former)
    {
        // They are German, which MediathekView does not say. Only next to the original it has to: it would give them its own language.
        var subtitles = former.Prepend(main).Select(entry => entry.SubtitleUrls).FirstOrDefault(urls => urls.Count > 0) ?? answer.Subtitles;
        return main with
        {
            // The ID of MediathekView, if there is one: with it, Jellyfin finds the metadata again.
            Id = former.Count > 0 ? former[0].Id : $"{IdPrefix}{programme}:{version.Language}{(version.HasAudioDescription ? "-ad" : string.Empty)}{(version.HasClearLanguage ? "-ks" : string.Empty)}{(version.HasSignLanguage ? "-dgs" : string.Empty)}",
            Duration = answer.Duration > TimeSpan.Zero ? answer.Duration : main.Duration,
            Size = null,
            Language = version.Language,
            IsOriginal = version.IsOriginal ? true : null,
            HasAudiodescription = version.HasAudioDescription,
            HasSignLanguage = version.HasSignLanguage,
            HasClearLanguage = version.HasClearLanguage,
            VideoUrls = version.VideoUrls,
            SubtitleUrls = subtitles.Select(url => url with { Language = version.IsOriginal ? url.Language ?? German : url.Language == German ? null : url.Language }).ToList(),
            Replaces = former,
        };
    }

    /// <summary>
    /// Finds out which version an entry of MediathekView is. Each one is only a single version, or another language would count as
    /// downloaded with it.
    /// </summary>
    private ArdVersion? FindVersion(ResultItemDto entry, IReadOnlyList<ArdVersion> versions)
    {
        var addresses = entry.VideoUrls.Select(video => video.Url).ToHashSet();
        var kind = GetKind(entry.Topic, entry.Title);
        return versions.FirstOrDefault(version => version.VideoUrls.Any(video => addresses.Contains(video.Url)))
            ?? versions.FirstOrDefault(version => GetKind(version) == kind)

            // Its title only says that it is not German if there is a German one, too.
            ?? (kind == VersionKind.Normal && versions.Count == 1 && versions[0].IsOriginal ? versions[0] : null);
    }

    private static VersionKind GetKind(ArdVersion version) => new(version.IsOriginal, version.HasAudioDescription, version.HasSignLanguage, version.HasClearLanguage);

    private VersionKind GetKind(string? topic, string title) => _videoParser.ParseVideoInfo(topic, title) is { } info
        ? new VersionKind(info.Language != German, info.HasAudiodescription, info.HasSignLanguage, info.HasClearLanguage)
        : VersionKind.Normal;

    private sealed record VersionKind(bool IsOriginal, bool HasAudioDescription, bool HasSignLanguage, bool HasClearLanguage)
    {
        public static VersionKind Normal { get; } = new(false, false, false, false);
    }
}
