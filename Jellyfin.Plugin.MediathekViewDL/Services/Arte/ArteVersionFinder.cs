using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <inheritdoc cref="IArteVersionFinder" />
/// <remarks>
/// MediathekView has another title for every language ("Beforeigners" is "Przybysze" in Polish), so one search does not find
/// them all. The number of the programme in the address of the page is the same, and that is enough to ask arte. What it answers
/// is also better than what MediathekView has: the language of the original, and subtitles that are no part of the picture.
/// </remarks>
public partial class ArteVersionFinder : VersionFinder<ArteProgrammeVersion>, IArteVersionFinder
{
    private const string Prefix = "arte:";

    private const int MaxWordsOfASeries = 3;

    // The same playlist has 1080p, 720p and 432p. So it fits every subscription, and the download takes the track it wants, see
    // VideoTrack. Only a player that opens a link chooses by itself. MediathekView lists the playlists of arte only with the second one.
    private static readonly int[] _playlistQualities = [3, 2, 1];

    private static readonly TimeSpan _sameCut = TimeSpan.FromSeconds(1);

    private readonly IArteClient _arteClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArteVersionFinder"/> class.
    /// </summary>
    /// <param name="arteClient">The client for arte.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart.</param>
    public ArteVersionFinder(IArteClient arteClient, IMemoryCache cache, ILogger<ArteVersionFinder> logger, TimeProvider? timeProvider = null, IOutageLog? outages = null)
        : base(cache, logger, timeProvider, outages)
    {
        _arteClient = arteClient;
    }

    /// <inheritdoc />
    public override string Broadcaster => "arte";

    /// <inheritdoc />
    protected override string IdPrefix => Prefix;

    /// <inheritdoc />
    public override bool IsWanted(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SearchArteLanguages == true;
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ArteEpisodeUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    public async Task<ResultItemDto?> AddSubtitlesAsync(ResultItemDto entry, IReadOnlySet<string>? languages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.SubtitlePlaylists.Count == 0)
        {
            return entry;
        }

        var subtitles = new List<SubtitleUrlDto>();
        foreach (var playlist in entry.SubtitlePlaylists)
        {
            if (await _arteClient.GetSubtitlesAsync(playlist, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                return null;
            }

            subtitles.AddRange(found);
        }

        return entry with
        {
            SubtitleUrls = subtitles
                .Where(subtitle => languages is null || languages.Contains(subtitle.Language!))
                .DistinctBy(subtitle => (subtitle.Language, subtitle.Kind))
                .OrderBy(subtitle => subtitle.Language != "deu")
                .ThenBy(subtitle => subtitle.Kind)
                .ToList(),
        };
    }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<ArteProgrammeVersion>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken) => _arteClient.GetVersionsAsync(programme, cancellationToken);

    /// <inheritdoc />
    protected override IEnumerable<ResultGroupDto> CreateGroups(string programme, IReadOnlyDictionary<string, IReadOnlyList<ArteProgrammeVersion>> answers, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(listed);

        return CreateEntries(programme, answers[programme], listed, title => IsRepeated(title, answers)).Select(ResultGroupDto.FromSingleVersion);
    }

    private static bool IsRepeated(string title, IReadOnlyDictionary<string, IReadOnlyList<ArteProgrammeVersion>> answers) => answers.Values
        .Where(versions => versions.Count > 0)
        .Select(GetPage)
        .Where(page => page.Subtitle is null && page.Title == title)
        .Skip(1)
        .Any();

    private static IEnumerable<ResultItemDto> CreateEntries(string programme, IReadOnlyList<ArteProgrammeVersion> versions, IReadOnlyList<ResultItemDto> listed, Func<string, bool> isRepeated)
    {
        // If the pages have cuts of their own, each one is best for its own language.
        var chosen = versions
            .GroupBy(version => version.Code)
            .Select(same => same.FirstOrDefault(version => LanguageCode.Normalize(version.Page) == version.Language) ?? same.First())
            .ToList();
        var replaced = listed.ToLookup(entry => FindVersion(entry, versions, chosen));

        // It names all versions.
        var page = GetPage(versions);
        var title = GetTitle(programme, versions, isRepeated);
        foreach (var version in chosen)
        {
            var former = replaced[version].ToList();
            var template = former.FirstOrDefault() ?? listed[0];
            yield return template with
            {
                // The ID of MediathekView, if there is one: with it, Jellyfin finds the metadata again.
                Id = former.Count > 0 ? template.Id : $"{Prefix}{programme}:{version.Code}",
                Title = title,
                Description = page.Description ?? template.Description,
                WebsiteUrl = page.Url,
                Channel = $"ARTE.{version.Page.ToUpperInvariant()}",
                Duration = version.Duration > TimeSpan.Zero ? version.Duration : template.Duration,
                Size = null,
                Language = version.Language,
                HasAudiodescription = ArteVersion.FromCode(version.Code)?.HasAudioDescription,
                VideoUrls = _playlistQualities.Select(quality => new VideoUrlDto { Url = version.VideoUrl, Quality = quality }).ToList(),
                SubtitleUrls = [],
                SubtitlePlaylists = GetSubtitlePlaylists(versions, version),
                Replaces = former,
            };
        }

        // A language arte does not offer any more, but MediathekView still lists.
        foreach (var entry in replaced[null])
        {
            yield return entry;
        }
    }

    // The German one, even if it has no video yet. If it does not know the programme at all, the French one.
    private static ArtePage GetPage(IReadOnlyList<ArteProgrammeVersion> versions) => versions[0].GermanPage
        ?? new ArtePage(versions[0].PageUrl, versions[0].Title, versions[0].Subtitle, versions[0].Description);

    /// <summary>
    /// Gets the title of the first page. If that is only the one of the series, all its episodes would be the same file: the
    /// German page calls each "28 Minuten", and what it is about is only on the French one. The title of an episode is longer,
    /// "Re: Trump treibt US-Forscher nach Europa".
    /// </summary>
    private static string GetTitle(string programme, IReadOnlyList<ArteProgrammeVersion> versions, Func<string, bool> isRepeated)
    {
        var (_, title, subtitle, _) = GetPage(versions);
        if (subtitle is null && ArteEpisodeUrl.IsPartOfSeries(programme) && (title.Split(' ').Length <= MaxWordsOfASeries || isRepeated(title)))
        {
            subtitle = versions.Select(version => version.Subtitle).FirstOrDefault(other => other is not null);
        }

        return subtitle is null ? title : $"{title} - {subtitle}";
    }

    // Older programmes have a stream of its own for every version, each with its own subtitles. All of them fit, unless they
    // belong to another cut.
    private static List<string> GetSubtitlePlaylists(IReadOnlyList<ArteProgrammeVersion> versions, ArteProgrammeVersion wanted) => versions
        .Where(version => (version.Duration - wanted.Duration).Duration() <= _sameCut)
        .DistinctBy(version => StreamId().Match(version.VideoUrl).Value)
        .Select(version => version.PagePlaylistUrl)
        .ToList();

    private static ArteProgrammeVersion? FindVersion(ResultItemDto entry, IReadOnlyList<ArteProgrammeVersion> versions, List<ArteProgrammeVersion> chosen)
    {
        // An entry without a code has the playlist of the page. It starts with the first version, which is not always German.
        var code = entry.VideoUrls.Select(video => ArteVersion.ReadCode(video.Url)).FirstOrDefault(code => code is not null) ?? versions[0].Code;
        var described = ArteVersion.FromCode(code);
        return chosen.Find(version => version.Code == code)
            ?? chosen.Find(version => ArteVersion.FromCode(version.Code) is { } other && (other.Language, other.HasAudioDescription) == (described?.Language, described?.HasAudioDescription));
    }

    [GeneratedRegex("(?<=/Generate/)[^/]+")]
    private static partial Regex StreamId();
}
