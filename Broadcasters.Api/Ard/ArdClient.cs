using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Broadcasters.Api.Ard;

/// <inheritdoc />
public partial class ArdClient : IArdClient
{
    private const string German = "deu";
    private const string Original = "ov";
    private const string Unknown = "und";

    // A documentary or a concert stands alone, too, but most of what is that long is a film.
    private static readonly TimeSpan _minimumOfAFilm = TimeSpan.FromMinutes(60);

    private readonly HttpClient _httpClient;
    private readonly ILogger<ArdClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArdClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public ArdClient(HttpClient httpClient, ILogger<ArdClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Gets how long one request may take.
    /// </summary>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    public async Task<ArdProgramme?> GetProgrammeAsync(string programme, CancellationToken cancellationToken)
    {
        try
        {
            // Without "embedded=false", the answer has the lists of other videos below the player, too, and is ten times as long.
            var url = new Uri($"https://api.ardmediathek.de/page-gateway/pages/ard/item/{Uri.EscapeDataString(programme)}?embedded=false&mcV6=true");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await _httpClient.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return ArdProgramme.NotFound;
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new BroadcasterBusyException(response.Headers.RetryAfter?.Delta);
            }

            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<Page>(timeout.Token).ConfigureAwait(false);
            return Read(page);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _logger.LogWarning("Could not ask the ARD about programme {Programme}: {Error}", programme, ex.Message);
            return null;
        }
    }

    private static ArdProgramme Read(Page? page)
    {
        var player = page?.Widgets is [var first, ..] ? first : null;
        var media = player?.MediaCollection?.Embedded;
        var versions = ReadVersions(media);
        if (versions.Count == 0 && player?.BlockedByFsk == true)
        {
            throw new AgeRestrictionException();
        }

        var title = page?.Title ?? player?.Title;
        if (string.IsNullOrWhiteSpace(title))
        {
            return ArdProgramme.NotFound;
        }

        var duration = TimeSpan.FromSeconds(media?.Meta?.DurationSeconds ?? 0);
        return new ArdProgramme(title, GetType(page!.CoreAssetType, player?.Show?.CoreAssetType, title, player?.Synopsis, duration), duration, versions, ReadSubtitles(media).ToList())
        {
            OnlySeason = player?.Show is { CoreAssetType: "SEASON_SERIES", AvailableSeasons: [var season] } && int.TryParse(season, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null,
        };
    }

    private static List<ArdVersion> ReadVersions(EmbeddedMedia? media) => (media?.Streams ?? []).OfType<Stream>()
        .Where(stream => stream.Kind is "main" or "sign-language")
        .SelectMany(stream => (stream.Media ?? []).OfType<Video>().Select(video => (Video: video, IsSigned: stream.Kind == "sign-language", Sound: video.Audios is [var sound, ..] ? sound : null)))

        // Each version also has a playlist, with the same qualities. With sign language, some have the other sounds once more, and
        // each would be a whole video: nobody needs both.
        .Where(found => found.Video is { MimeType: "video/mp4", Url: not null }
            && (found.Sound?.Kind == "standard" || (!found.IsSigned && found.Sound?.Kind is "audio-description" or "speech-optimized")))
        .GroupBy(found => (Language: GetLanguage(found.Sound!.LanguageCode, media!.Meta?.OvLanguageCode), found.Sound.Kind, found.IsSigned), found => found.Video)
        .Select(version => new ArdVersion(
            version.Key.Language,
            version.Key.Kind == "audio-description",
            version.Key.IsSigned,
            version.Key.Kind == "speech-optimized",
            version
                .OrderByDescending(video => video.MaxVResolutionPx)
                .DistinctBy(video => GetQuality(video.MaxVResolutionPx))
                .Select(video => new VideoUrlDto { Url = video.Url!, Quality = GetQuality(video.MaxVResolutionPx) })
                .ToList()))
        .ToList();

    // The same as MediathekView's: HD, standard and small.
    private static int GetQuality(int? height) => height switch
    {
        >= 1080 => 3,
        >= 720 => 2,
        _ => 1,
    };

    // "ov" is the original, whose language is only named for the whole page. If that is German, there are several of them. Without
    // any code it is not said to be something else than German.
    private static string GetLanguage(string? code, string? original)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return German;
        }

        var language = LanguageCode.Normalize((code == Original ? original : code.Split('-')[0]) ?? Unknown);
        return language.Length != 3 || (code == Original && language == German) ? Unknown : language;
    }

    private static IEnumerable<SubtitleUrlDto> ReadSubtitles(EmbeddedMedia? media) =>
        from subtitle in (media?.Subtitles ?? []).OfType<Subtitle>()
        from source in (subtitle.Sources ?? []).OfType<SubtitleSource>()
        where source is { Kind: "webvtt", Url: not null }
        select new SubtitleUrlDto
        {
            Url = source.Url!,
            Type = SubtitleType.WEBVTT,
            Language = LanguageCode.Normalize(subtitle.LanguageCode ?? Unknown),
            Kind = subtitle.Kind == "closed-captions" ? SubtitleKind.HearingImpaired : SubtitleKind.Full,
        };

    /// <summary>
    /// Tells what a programme is. The ARD has a type for all kinds of extras, but films are episodes, too: of a collection
    /// ("Filme in der ARD", "Tatort") or of a series of their own.
    /// </summary>
    private static ResultGroupType? GetType(string? type, string? show, string title, string? description, TimeSpan duration) => type switch
    {
        "EXTRA_TRAILER" => ResultGroupType.Trailer,
        not null when type.StartsWith("EXTRA_", StringComparison.Ordinal) => ResultGroupType.Extra,
        "EPISODE" when show == "SINGLE" && (duration >= _minimumOfAFilm || FilmDescription().IsMatch(description ?? string.Empty)) => ResultGroupType.Movie,
        "EPISODE" when show == "INFINITE_SERIES" && FilmDescription().IsMatch(description ?? string.Empty) && !EpisodeNumber().IsMatch(title) => ResultGroupType.Movie,

        // Neither does "SECTION" say anything. It is an item of a magazine, but also a whole football match.
        _ => null,
    };

    // "Spielfilm Deutschland 2023", "DEFA-Märchenfilm DDR 1962 +++ Rotkäppchen lebt ..."
    [GeneratedRegex(@"^\s*(?:DEFA-)?(?:Spiel|Fernseh|Kino|Märchen|Kinder|Jugend|Animations|Zeichentrick|Trick|Kurz|Dokumentar)film\b[^\r\n+]{0,60}\b(?:19|20)\d\d\b")]
    private static partial Regex FilmDescription();

    [GeneratedRegex(@"S\d+/E\d+|\bFolge \d+|\(\d{1,3}(?:/\d{1,3})?\)")]
    private static partial Regex EpisodeNumber();

    private sealed record Page(string? CoreAssetType, string? Title, IReadOnlyList<Widget>? Widgets);

    private sealed record Widget(MediaCollection? MediaCollection, bool? BlockedByFsk, string? Title, string? Synopsis, Show? Show);

    private sealed record Show(string? CoreAssetType, IReadOnlyList<string>? AvailableSeasons);

    private sealed record MediaCollection(EmbeddedMedia? Embedded);

    private sealed record EmbeddedMedia(Meta? Meta, IReadOnlyList<Stream>? Streams, IReadOnlyList<Subtitle>? Subtitles);

    private sealed record Meta(double? DurationSeconds, string? OvLanguageCode);

    private sealed record Stream(string? Kind, IReadOnlyList<Video>? Media);

    private sealed record Video(string? Url, string? MimeType, int? MaxVResolutionPx, IReadOnlyList<Audio>? Audios);

    private sealed record Audio(string? Kind, string? LanguageCode);

    private sealed record Subtitle(string? Kind, string? LanguageCode, IReadOnlyList<SubtitleSource>? Sources);

    private sealed record SubtitleSource(string? Kind, string? Url);
}
