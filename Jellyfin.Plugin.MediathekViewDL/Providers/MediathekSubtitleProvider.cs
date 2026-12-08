using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Jellyfin subtitle provider that offers the WebVTT subtitles of the German public broadcasters
/// (via MediathekViewWeb) for movies and episodes.
/// </summary>
/// <remarks>
/// The Mediathek entry is resolved via <see cref="IMediathekMetadataResolver"/>: download history /
/// provider id / embedded metadata give a sure match, the fuzzy search is only used as a fallback
/// (and never when Jellyfin requires a perfect match).
/// Only WebVTT is offered, as Jellyfin does not accept TTML files as external subtitles.
/// Unlike the metadata providers, subtitle providers are not discovered by Jellyfin and must be
/// registered in the DI container (see <see cref="ServiceRegistrator"/>).
/// </remarks>
public sealed class MediathekSubtitleProvider : ISubtitleProvider, IDisposable
{
    /// <summary>
    /// The subtitle format that is returned to Jellyfin.
    /// </summary>
    public const string SubtitleFormat = "vtt";

    private const string DefaultLanguage = "deu";
    private const int MaxSearchResults = 5;
    private const int MaxCacheEntries = 1000;

    private static readonly string[] _germanLanguageCodes = ["de", "deu", "ger"];
    private static readonly TimeSpan _minRuntimeTolerance = TimeSpan.FromMinutes(2);

    private static readonly MemoryCacheEntryOptions _cacheOptions = new()
    {
        SlidingExpiration = TimeSpan.FromHours(6),
        Size = 1,
    };

    private readonly IMediathekMetadataResolver _resolver;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekSubtitleProvider> _logger;

    // Subtitle id -> download info. The ids are opaque hashes, so GetSubtitles only downloads urls this provider found itself.
    private readonly MemoryCache _subtitleCache = new(new MemoryCacheOptions { SizeLimit = MaxCacheEntries });

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekSubtitleProvider"/> class.
    /// </summary>
    /// <param name="resolver">The resolver used to find the Mediathek entry of a library item.</param>
    /// <param name="httpClientFactory">The http client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekSubtitleProvider(IMediathekMetadataResolver resolver, IHttpClientFactory httpClientFactory, ILogger<MediathekSubtitleProvider> logger)
    {
        _resolver = resolver;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public IEnumerable<VideoContentType> SupportedMediaTypes => [VideoContentType.Episode, VideoContentType.Movie];

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The Mediathek only offers German subtitles.
        if (!IsGermanRequest(request))
        {
            return [];
        }

        var language = string.IsNullOrWhiteSpace(request.Language) ? DefaultLanguage : request.Language;
        var lookup = CreateLookup(request);

        // 1. Sure match: download history, provider id or embedded metadata.
        var exact = await _resolver.ResolveItemAsync(lookup with { AllowSearch = false }, cancellationToken).ConfigureAwait(false);
        if (exact is not null)
        {
            if (GetWebVttUrl(exact) is null && exact.Source == MediathekMetadataSource.Embedded && !string.IsNullOrWhiteSpace(exact.Id))
            {
                // The embedded metadata only contains a subtitle url if subtitles were downloaded: ask the API by ID.
                exact = await ResolveByIdAsync(exact.Id, cancellationToken).ConfigureAwait(false) ?? exact;
            }

            var url = GetWebVttUrl(exact);
            if (url is null)
            {
                _logger.LogDebug("Mediathek entry {Id} of {Path} has no WebVTT subtitle", exact.Id, request.MediaPath);
                return [];
            }

            return [ToRemoteSubtitleInfo(exact, url, language, isExactMatch: true)];
        }

        // 2. Fallback: fuzzy search (not guaranteed to be the right entry).
        if (request.IsPerfectMatch)
        {
            return [];
        }

        var candidates = await _resolver.SearchItemsAsync(lookup, cancellationToken).ConfigureAwait(false);
        return candidates
            .Where(c => IsRuntimeMatch(request.RuntimeTicks, c.Duration))
            .Select(c => (Item: c, Url: GetWebVttUrl(c)))
            .Where(c => c.Url is not null)
            .DistinctBy(c => c.Url)
            .Take(MaxSearchResults)
            .Select(c => ToRemoteSubtitleInfo(c.Item, c.Url!, language, isExactMatch: false))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id) || !_subtitleCache.TryGetValue(id, out CachedSubtitle? subtitle) || subtitle is null)
        {
            throw new ResourceNotFoundException($"Unknown or expired MediathekViewWeb subtitle id '{id}'. Please search for subtitles again.");
        }

        _logger.LogInformation("Downloading Mediathek subtitle from {Url}", subtitle.Url);

        var client = _httpClientFactory.CreateClient(NamedClient.Default);
        using var response = await client.GetAsync(new Uri(subtitle.Url), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var content = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        if (!IsWebVtt(content))
        {
            throw new InvalidDataException($"The subtitle downloaded from '{subtitle.Url}' is not a valid WebVTT file.");
        }

        return new SubtitleResponse
        {
            Format = SubtitleFormat,
            Language = subtitle.Language,
            IsForced = false,
            IsHearingImpaired = false,
            Stream = new MemoryStream(content),
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _subtitleCache.Dispose();
    }

    /// <summary>
    /// Determines whether the given content is a WebVTT file (optionally prefixed by a BOM / whitespace).
    /// </summary>
    /// <param name="content">The raw content.</param>
    /// <returns>True if the content starts with the WEBVTT signature.</returns>
    internal static bool IsWebVtt(byte[] content)
    {
        if (content.Length == 0)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(content, 0, Math.Min(content.Length, 64)).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return text.StartsWith("WEBVTT", StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks whether the runtime of the library item matches the duration of a Mediathek entry.
    /// </summary>
    /// <param name="runtimeTicks">The runtime of the library item, if known.</param>
    /// <param name="duration">The duration of the Mediathek entry, if known.</param>
    /// <returns>True if both match (max. 10 %, at least 2 minutes difference) or one of them is unknown.</returns>
    internal static bool IsRuntimeMatch(long? runtimeTicks, TimeSpan? duration)
    {
        if (runtimeTicks is not > 0 || duration is not { } entryDuration || entryDuration <= TimeSpan.Zero)
        {
            return true;
        }

        var runtime = TimeSpan.FromTicks(runtimeTicks.Value);
        var tolerance = TimeSpan.FromTicks(Math.Max(_minRuntimeTolerance.Ticks, runtime.Ticks / 10));
        return (runtime - entryDuration).Duration() <= tolerance;
    }

    private static string? GetWebVttUrl(MediathekItemMetadata metadata)
    {
        return metadata.SubtitleUrls.FirstOrDefault(s => s.Type == SubtitleType.WEBVTT)?.Url;
    }

    private static bool IsGermanRequest(SubtitleSearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Language) && string.IsNullOrWhiteSpace(request.TwoLetterISOLanguageName))
        {
            return true;
        }

        return _germanLanguageCodes.Contains(request.TwoLetterISOLanguageName, StringComparer.OrdinalIgnoreCase)
               || _germanLanguageCodes.Contains(request.Language, StringComparer.OrdinalIgnoreCase);
    }

    private static MediathekItemLookup CreateLookup(SubtitleSearchRequest request)
    {
        var isEpisode = request.ContentType == VideoContentType.Episode;
        return new MediathekItemLookup
        {
            Path = request.MediaPath,
            Name = request.Name,
            SeasonNumber = isEpisode ? request.ParentIndexNumber : null,
            EpisodeNumber = isEpisode ? request.IndexNumber : null,
            IsEpisode = isEpisode,
            SeriesTopic = isEpisode
                ? (string.IsNullOrWhiteSpace(request.SeriesName) ? MediathekMetadataResolver.GetSeriesFolderName(request.MediaPath) : request.SeriesName)
                : null,
            ProviderIds = MediathekProviderHelper.Copy(request.ProviderIds),
            AllowSearch = true,
        };
    }

    private static string CreateSubtitleId(string url, string language)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(language + "|" + url));
        return Convert.ToHexString(hash, 0, 16);
    }

    private Task<MediathekItemMetadata?> ResolveByIdAsync(string id, CancellationToken cancellationToken)
    {
        var lookup = new MediathekItemLookup
        {
            ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [MediathekProviderConstants.IdKey] = id },
            AllowSearch = false,
        };
        return _resolver.ResolveItemAsync(lookup, cancellationToken);
    }

    private RemoteSubtitleInfo ToRemoteSubtitleInfo(MediathekItemMetadata metadata, string url, string language, bool isExactMatch)
    {
        var id = CreateSubtitleId(url, language);
        _subtitleCache.Set(id, new CachedSubtitle(url, language), _cacheOptions);

        var name = string.IsNullOrWhiteSpace(metadata.Topic) || string.Equals(metadata.Topic, metadata.OriginalTitle, StringComparison.OrdinalIgnoreCase)
            ? metadata.OriginalTitle
            : $"{metadata.Topic} - {metadata.OriginalTitle}";

        return new RemoteSubtitleInfo
        {
            Id = id,
            ProviderName = Name,
            Name = name,
            Format = SubtitleFormat,
            ThreeLetterISOLanguageName = language,
            Author = metadata.Channel,
            Comment = isExactMatch
                ? "Sicherer Treffer (MediathekView-ID)"
                : "Treffer über Titelsuche (nicht garantiert)",
            DateCreated = metadata.Timestamp?.UtcDateTime,
            IsHashMatch = isExactMatch,
            Forced = false,
            HearingImpaired = false,
            AiTranslated = false,
            MachineTranslated = false,
        };
    }

    private sealed record CachedSubtitle(string Url, string Language);
}
