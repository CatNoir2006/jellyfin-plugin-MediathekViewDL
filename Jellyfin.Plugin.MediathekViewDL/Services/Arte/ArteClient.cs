using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <inheritdoc />
/// <remarks>
/// The German and the French page together have nearly always every language the others have, but the German one alone does
/// not: each of the two can have a cut of its own, and then only its own languages.
/// </remarks>
public partial class ArteClient : IArteClient
{
    private const string German = "de";

    // "ERROR_AGE_RESTRICTION_16" by day. At night it is only a warning, and the versions are there.
    private const string AgeRestriction = "ERROR_AGE_RESTRICTION";

    private static readonly string[] _pages = [German, "fr"];

    // What can be watched before the programme is available: an excerpt or the trailer.
    private static readonly string[] _previews = ["CLIP", "TRAILER"];

    // What arte asks for itself.
    private static readonly TimeSpan _defaultRetryAfter = TimeSpan.FromSeconds(60);

    private readonly HttpClient _httpClient;
    private readonly ILogger<ArteClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArteClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public ArteClient(HttpClient httpClient, ILogger<ArteClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Gets how long one request may take.
    /// </summary>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArteProgrammeVersion>?> GetVersionsAsync(string programme, CancellationToken cancellationToken)
    {
        var versions = new List<ArteProgrammeVersion>();
        ArtePage? german = null;
        var isRestricted = false;
        foreach (var page in _pages)
        {
            try
            {
                var url = new Uri($"https://api.arte.tv/api/player/v2/config/{page}/{Uri.EscapeDataString(programme)}");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(RequestTimeout);
                using var response = await _httpClient.GetAsync(url, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new ArteBusyException(response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero ? delta : _defaultRetryAfter);
                }

                response.EnsureSuccessStatusCode();
                var answer = await response.Content.ReadFromJsonAsync<PlayerAnswer>(timeout.Token).ConfigureAwait(false);
                versions.AddRange(ReadVersions(answer?.Data?.Attributes, programme, page));
                isRestricted |= answer?.Data?.Attributes?.Error?.Code?.StartsWith(AgeRestriction, StringComparison.Ordinal) == true;
                if (page == German && versions.Count == 0)
                {
                    german = ReadPage(answer?.Data?.Attributes?.Metadata, programme, page);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                _logger.LogWarning("Could not ask arte for the languages of programme {Programme}: {Error}", programme, ex.Message);
                return null;
            }
        }

        if (isRestricted && versions.Count == 0)
        {
            throw new ArteAgeRestrictionException();
        }

        return german is null ? versions : versions.ConvertAll(version => version with { GermanPage = german });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubtitleUrlDto>?> GetSubtitlesAsync(string playlistUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await _httpClient.GetAsync(new Uri(playlistUrl), timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return [];
            }

            response.EnsureSuccessStatusCode();
            var playlist = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return SubtitleTrack().Matches(playlist).Select(track => ReadSubtitle(track.Value)).OfType<SubtitleUrlDto>().ToList();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning("Could not read the subtitles of '{Url}': {Error}", playlistUrl, ex.Message);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<ArteSoundtrackAnswer?> GetFirstSoundtrackAsync(string playlistUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await _httpClient.GetAsync(new Uri(playlistUrl), timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return new ArteSoundtrackAnswer(null);
            }

            response.EnsureSuccessStatusCode();
            var playlist = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (playlist.StartsWith("#EXTM3U", StringComparison.Ordinal))
            {
                var tracks = SoundTrack().Matches(playlist).Select(track => track.Value).ToList();
                return new ArteSoundtrackAnswer(ReadSoundtrack(tracks.Find(track => track.Contains("DEFAULT=YES", StringComparison.Ordinal)) ?? tracks.FirstOrDefault() ?? string.Empty));
            }

            _logger.LogWarning("'{Url}' is no playlist.", playlistUrl);
            return null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            // The last one: an unknown encoding
            _logger.LogWarning("Could not read the language of '{Url}': {Error}", playlistUrl, ex.Message);
            return null;
        }
    }

    private static ArteSoundtrack ReadSoundtrack(string track)
    {
        // "vof-fra" is an original in French, "va-deu" a German version and "vaaud-deu" one with audio description.
        var version = TrackVersion().Match(track);
        var code = version.Groups["code"].Value;
        var language = GetLanguage(version.Success ? version.Groups["language"].Value : TrackLanguage().Match(track).Groups["value"].Value);
        return new ArteSoundtrack(language ?? "und", code.StartsWith("vo", StringComparison.Ordinal), code.EndsWith("aud", StringComparison.Ordinal));
    }

    private static SubtitleUrlDto? ReadSubtitle(string track)
    {
        var language = GetLanguage(TrackLanguage().Match(track).Groups["value"].Value);
        var address = TrackAddress().Match(track);

        // The original has some tracks twice: under their language, and once more under the one of the original for players
        // that must not leave them out.
        if (language is null || !address.Success || track.Contains("subtitle.mandatory", StringComparison.Ordinal))
        {
            return null;
        }

        return new SubtitleUrlDto
        {
            // The track is a playlist, too, with a single file of the same name.
            Url = address.Groups["value"].Value + ".vtt",
            Type = SubtitleType.WEBVTT,
            Language = language,
            Kind = track.Contains("FORCED=YES", StringComparison.Ordinal) ? SubtitleKind.Forced
                : track.Contains("describes-music-and-sound", StringComparison.Ordinal) ? SubtitleKind.HearingImpaired
                : SubtitleKind.Full,
        };
    }

    private static IEnumerable<ArteProgrammeVersion> ReadVersions(PlayerAttributes? attributes, string programme, string page)
    {
        // A programme that is not available has no streams, or a preview under another number.
        if (attributes?.Metadata is not { } metadata
            || attributes.Live == true
            || metadata.ProviderId != programme
            || (attributes.Stickers ?? []).Any(sticker => _previews.Contains(sticker.Code)))
        {
            yield break;
        }

        if (ReadPage(metadata, programme, page) is not { } described)
        {
            yield break;
        }

        foreach (var stream in attributes.Streams ?? [])
        {
            foreach (var version in stream.Versions ?? [])
            {
                // Mixed versions ("VOEU[ALL]") have no playlist of their own.
                if (ArteVersion.FromCode(version.Code) is not { } known || version.Code!.StartsWith("VOEU", StringComparison.Ordinal))
                {
                    continue;
                }

                // The playlist of the page has all versions, German or French first. With the code in place of the
                // language it only has this one.
                var videoUrl = PlaylistLanguage().Replace(stream.Url ?? string.Empty, Uri.EscapeDataString(version.Code), 1);
                if (videoUrl == stream.Url)
                {
                    continue;
                }

                yield return new ArteProgrammeVersion(
                    version.Code,
                    GetLanguage(version.AudioLanguage) ?? known.Language,
                    videoUrl,
                    stream.Url!,
                    page,
                    described.Url,
                    described.Title,
                    described.Subtitle,
                    described.Description,
                    TimeSpan.FromSeconds(metadata.Duration?.Seconds ?? 0));
            }
        }
    }

    private static ArtePage? ReadPage(PlayerMetadata? metadata, string programme, string page) =>
        metadata?.ProviderId != programme || string.IsNullOrWhiteSpace(metadata.Title) ? null : new ArtePage(
            metadata.Link?.Url ?? $"https://www.arte.tv/{page}/videos/{programme}/",
            metadata.Title,
            string.IsNullOrWhiteSpace(metadata.Subtitle) ? null : metadata.Subtitle,
            metadata.Description);

    // Empty for music, "mul" for an original in several languages.
    private static string? GetLanguage(string? code) => string.IsNullOrWhiteSpace(code) || code is "mul" or "und" ? null : AudioLanguageList.Normalize(code);

    [GeneratedRegex(@"(?<=/Generate/[^/]+/)[a-z]{2}(?=/)")]
    private static partial Regex PlaylistLanguage();

    [GeneratedRegex(@"#EXT-X-MEDIA:TYPE=SUBTITLES,[^\r\n]*")]
    private static partial Regex SubtitleTrack();

    [GeneratedRegex(@"#EXT-X-MEDIA:TYPE=AUDIO,[^\r\n]*")]
    private static partial Regex SoundTrack();

    [GeneratedRegex(@"tv\.arte\.audio\.version\.(?<code>[a-z]+)-(?<language>[a-z]{3})\b")]
    private static partial Regex TrackVersion();

    [GeneratedRegex(@",LANGUAGE=""(?<value>[^""]*)""")]
    private static partial Regex TrackLanguage();

    [GeneratedRegex(@",URI=""(?<value>https://[^""?]+)\.m3u8")]
    private static partial Regex TrackAddress();

    private sealed record PlayerAnswer(PlayerData? Data);

    private sealed record PlayerData(PlayerAttributes? Attributes);

    private sealed record PlayerAttributes(PlayerMetadata? Metadata, bool? Live, IReadOnlyList<PlayerStream>? Streams, IReadOnlyList<PlayerSticker>? Stickers, PlayerError? Error);

    private sealed record PlayerMetadata(string? ProviderId, string? Title, string? Subtitle, string? Description, PlayerLink? Link, PlayerDuration? Duration);

    private sealed record PlayerLink(string? Url);

    private sealed record PlayerDuration(double? Seconds);

    private sealed record PlayerStream(string? Url, IReadOnlyList<PlayerVersion>? Versions);

    private sealed record PlayerVersion(string? Code, string? AudioLanguage);

    private sealed record PlayerSticker(string? Code);

    private sealed record PlayerError(string? Code);
}
