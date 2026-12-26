using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Broadcasters.Api.Zdf;

/// <inheritdoc />
public class ZdfClient : IZdfClient
{
    private const string German = "deu";
    private const string Unknown = "und";
    private const string Original = "ot";
    private const string AudioDescription = "ad";

    // The page of a film is not the video, but has nearly the same number.
    private const string FilmSuffix = "-movie";

    // A documentary can have a page like that, too. The ARD has the same limit.
    private static readonly TimeSpan _minimumOfAFilm = TimeSpan.FromMinutes(60);

    private readonly HttpClient _httpClient;
    private readonly ILogger<ZdfClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZdfClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public ZdfClient(HttpClient httpClient, ILogger<ZdfClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Gets how long one request may take.
    /// </summary>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    public async Task<BroadcasterProgramme?> GetProgrammeAsync(string programme, CancellationToken cancellationToken)
    {
        try
        {
            var document = await AskAsync(programme, cancellationToken).ConfigureAwait(false);
            var isFilm = document?.ExternalId?.EndsWith(FilmSuffix, StringComparison.Ordinal) == true;
            if (isFilm)
            {
                document = await AskAsync(document!.ExternalId![..^FilmSuffix.Length], cancellationToken).ConfigureAwait(false);
            }

            return Read(document, isFilm);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _logger.LogWarning("Could not ask the ZDF about programme {Programme}: {Error}", programme, ex.Message);
            return null;
        }
    }

    private static BroadcasterProgramme Read(Document? document, bool isFilm)
    {
        if (string.IsNullOrWhiteSpace(document?.Titel))
        {
            return BroadcasterProgramme.NotFound;
        }

        var versions = ReadVersions(document);
        if (versions.Count == 0 && document is { FskCheck: true, Fsk: ['f', 's', 'k', ..] } && ReadNumber(document.Fsk[3..]) is >= 12 and var age)
        {
            throw new AgeRestrictionException(age);
        }

        var duration = TimeSpan.FromSeconds(document.Length ?? 0);
        return new BroadcasterProgramme(document.Titel, isFilm && duration >= _minimumOfAFilm ? ResultGroupType.Movie : null, duration, versions, ReadSubtitles(document).ToList())
        {
            Season = ReadNumber(document.SeasonNumber),
            Episode = ReadNumber(document.EpisodeNumber),
        };
    }

    // Each version also has playlists, and the same files on a second server.
    private static List<ProgrammeVersion> ReadVersions(Document document) => (document.Formitaeten ?? []).OfType<Format>()
        .Where(format => format is { MimeType: "video/mp4", Url: not null, Class: "main" or Original or AudioDescription } && GetQuality(format.Quality) is not null)
        .GroupBy(format => (Language: GetLanguage(format), HasAudioDescription: format.Class == AudioDescription))
        .Select(version => new ProgrammeVersion(
            version.Key.Language,
            version.Key.HasAudioDescription,
            HasSignLanguage: false,
            HasClearLanguage: false,
            version
                .Select(format => new VideoUrlDto { Url = format.Url!, Quality = GetQuality(format.Quality)!.Value })
                .DistinctBy(video => video.Quality)
                .OrderByDescending(video => video.Quality)
                .ToList()))
        .ToList();

    // The same as MediathekView's: HD, standard and small. It does not know the one above, 4K with HDR.
    private static int? GetQuality(string? quality) => quality switch
    {
        "uhd" => 4,
        "fhd" => 3,
        "hd" => 2,
        "high" => 1,
        _ => null,
    };

    private static string GetLanguage(Format format)
    {
        var language = LanguageCode.Normalize(format.Language ?? (format.Class == Original ? Unknown : German));
        return language.Length != 3 || (format.Class == Original && language == German) ? Unknown : language;
    }

    private static IEnumerable<SubtitleUrlDto> ReadSubtitles(Document document) =>
        from caption in (document.Captions ?? []).OfType<Caption>()
        where caption is { Format: "webvtt", Uri: not null }
        select new SubtitleUrlDto
        {
            Url = caption.Uri!,
            Type = SubtitleType.WEBVTT,
            Language = LanguageCode.Normalize(caption.Language ?? Unknown),
            Kind = caption.Class == "hoh" ? SubtitleKind.HearingImpaired : SubtitleKind.Full,
        };

    private static int? ReadNumber(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private async Task<Document?> AskAsync(string id, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        using var response = await _httpClient.GetAsync(new Uri($"https://zdf-prod-futura.zdf.de/mediathekV2/document/{Uri.EscapeDataString(id)}"), timeout.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new BroadcasterBusyException(response.Headers.RetryAfter?.Delta);
        }

        response.EnsureSuccessStatusCode();

        // Some pages have an empty list in place of the document.
        var answer = await response.Content.ReadFromJsonAsync<Answer>(timeout.Token).ConfigureAwait(false);
        return answer?.Document.ValueKind == JsonValueKind.Object ? answer.Document.Deserialize<Document>(JsonSerializerOptions.Web) : null;
    }

    private sealed record Answer(JsonElement Document);

    private sealed record Document(
        string? Titel,
        string? ExternalId,
        double? Length,
        string? Fsk,
        bool? FskCheck,
        string? SeasonNumber,
        string? EpisodeNumber,
        IReadOnlyList<Format?>? Formitaeten,
        IReadOnlyList<Caption?>? Captions);

    private sealed record Format(string? Url, string? MimeType, string? Quality, string? Language, string? Class);

    private sealed record Caption(string? Uri, string? Format, string? Language, string? Class);
}
