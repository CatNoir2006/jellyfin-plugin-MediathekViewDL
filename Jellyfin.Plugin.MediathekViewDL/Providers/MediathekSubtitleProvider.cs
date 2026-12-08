using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Jellyfin subtitle provider that offers the WebVTT subtitles from MediathekViewWeb for movies and episodes.
/// </summary>
/// <remarks>
/// Lookup order:
/// <list type="number">
/// <item><description>ID from the download history → subtitle url from MediathekViewWeb (exact match).</description></item>
/// <item><description>Subtitle url from the embedded metadata (exact match).</description></item>
/// <item><description>ID from the embedded metadata → subtitle url from MediathekViewWeb (exact match).</description></item>
/// <item><description>Search on MediathekViewWeb by title, topic and episode number (partial matches). For episodes the topic
/// stored at the series by the metadata provider, the series name and the series folder name are tried in this order.</description></item>
/// </list>
/// Subtitle providers are resolved by Jellyfin via DI, so this class must be registered in <see cref="ServiceRegistrator"/>.
/// </remarks>
public sealed class MediathekSubtitleProvider : ISubtitleProvider, IDisposable
{
    private const string SubtitleFormat = "vtt";
    private const string DefaultLanguage = "deu";

    private static readonly string[] _germanLanguageCodes = ["de", "deu", "ger"];

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IEmbeddedMetadataReader _embeddedMetadataReader;
    private readonly IMediathekViewApiClient _apiClient;
    private readonly IMediathekMetadataResolver _resolver;
    private readonly ILibraryManager _libraryManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekSubtitleProvider> _logger;

    // Subtitle id -> url. The ids are opaque hashes, so GetSubtitles only downloads urls this provider found itself.
    private readonly MemoryCache _urlCache = new(new MemoryCacheOptions { SizeLimit = 1000 });

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekSubtitleProvider"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history repository.</param>
    /// <param name="embeddedMetadataReader">The reader for metadata embedded into downloaded files.</param>
    /// <param name="apiClient">The MediathekViewWeb API client.</param>
    /// <param name="resolver">The metadata resolver used for the search.</param>
    /// <param name="libraryManager">The library manager, used to find the series of an episode.</param>
    /// <param name="httpClientFactory">The http client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekSubtitleProvider(
        IDownloadHistoryRepository historyRepository,
        IEmbeddedMetadataReader embeddedMetadataReader,
        IMediathekViewApiClient apiClient,
        IMediathekMetadataResolver resolver,
        ILibraryManager libraryManager,
        IHttpClientFactory httpClientFactory,
        ILogger<MediathekSubtitleProvider> logger)
    {
        _historyRepository = historyRepository;
        _embeddedMetadataReader = embeddedMetadataReader;
        _apiClient = apiClient;
        _resolver = resolver;
        _libraryManager = libraryManager;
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
        if (!_germanLanguageCodes.Contains(request.TwoLetterISOLanguageName, StringComparer.OrdinalIgnoreCase)
            && !_germanLanguageCodes.Contains(request.Language, StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        var language = string.IsNullOrWhiteSpace(request.Language) ? DefaultLanguage : request.Language;

        // 1. ID from the download history → ask MediathekViewWeb.
        var historyEntry = await _historyRepository.GetByDownloadPathAsync(request.MediaPath).ConfigureAwait(false);
        var entry = await GetEntryAsync(historyEntry?.ItemId, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Subtitle search for {Path}: history ID {Id}, API entry found: {Found}", request.MediaPath, historyEntry?.ItemId, entry is not null);
        if (GetWebVttUrl(entry?.SubtitleUrls) is { } historyUrl)
        {
            return [CreateInfo(historyUrl, entry!.Topic, entry.Title, entry.Channel, entry.Timestamp, language, true)];
        }

        // 2. Subtitle url from the embedded metadata.
        var embedded = await _embeddedMetadataReader.ReadAsync(request.MediaPath, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Subtitle search for {Path}: embedded ID {Id}, embedded subtitle {Url}", request.MediaPath, embedded?.Id, embedded?.SubtitleUrl);
        if (embedded is not null && IsWebVttUrl(embedded.SubtitleUrl))
        {
            return [CreateInfo(embedded.SubtitleUrl!, embedded.OriginalTopic, embedded.OriginalTitle, embedded.Channel, embedded.Timestamp, language, true)];
        }

        // 3. ID from the embedded metadata → ask MediathekViewWeb.
        entry = await GetEntryAsync(embedded?.Id, cancellationToken).ConfigureAwait(false);
        if (GetWebVttUrl(entry?.SubtitleUrls) is { } embeddedIdUrl)
        {
            return [CreateInfo(embeddedIdUrl, entry!.Topic, entry.Title, entry.Channel, entry.Timestamp, language, true)];
        }

        // 4. Search on MediathekViewWeb (partial matches only).
        if (request.IsPerfectMatch)
        {
            return [];
        }

        var isEpisode = request.ContentType == VideoContentType.Episode;

        // 4a. Title and topic from the embedded metadata (the original MediathekView values).
        if (embedded is not null)
        {
            var embeddedMatches = await SearchPartialMatchesAsync(
                request.MediaPath,
                embedded.OriginalTitle,
                [embedded.OriginalTopic],
                embedded.SeasonNumber ?? request.ParentIndexNumber,
                embedded.EpisodeNumber ?? request.IndexNumber,
                language,
                cancellationToken).ConfigureAwait(false);
            if (embeddedMatches.Count > 0)
            {
                return embeddedMatches;
            }
        }

        // 4b. Name and series topics from Jellyfin.
        return await SearchPartialMatchesAsync(
            request.MediaPath,
            request.Name,
            isEpisode ? GetSeriesTopics(request) : [],
            isEpisode ? request.ParentIndexNumber : null,
            isEpisode ? request.IndexNumber : null,
            language,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        if (!_urlCache.TryGetValue(id, out CachedSubtitle? subtitle) || subtitle is null)
        {
            throw new ResourceNotFoundException($"Unknown or expired subtitle id '{id}'. Please search for subtitles again.");
        }

        var client = _httpClientFactory.CreateClient(NamedClient.Default);
        var content = await client.GetByteArrayAsync(new Uri(subtitle.Url), cancellationToken).ConfigureAwait(false);

        return new SubtitleResponse
        {
            Format = SubtitleFormat,
            Language = subtitle.Language,
            Stream = new MemoryStream(content),
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _urlCache.Dispose();
    }

    private static string? GetWebVttUrl(IEnumerable<SubtitleUrlDto>? subtitleUrls)
    {
        return subtitleUrls?.FirstOrDefault(s => s.Type == SubtitleType.WEBVTT)?.Url;
    }

    private static bool IsWebVttUrl(string? url)
    {
        return !string.IsNullOrWhiteSpace(url)
               && (url.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) || url.Contains("webvtt", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Searches MediathekViewWeb for partial matches: first with each topic, then by title alone
    /// (the topic can differ from the series name, e.g. "Hubert und Staller" vs. "Hubert ohne Staller").
    /// </summary>
    private async Task<IReadOnlyList<RemoteSubtitleInfo>> SearchPartialMatchesAsync(
        string? path,
        string? name,
        IEnumerable<string?> topics,
        int? seasonNumber,
        int? episodeNumber,
        string language,
        CancellationToken cancellationToken)
    {
        var searchTopics = topics
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Without a topic only the title can be searched for.
        if (!string.IsNullOrWhiteSpace(name))
        {
            searchTopics.Add(null);
        }

        foreach (var topic in searchTopics)
        {
            var results = await _resolver.SearchItemsAsync(
                new MediathekItemLookup
                {
                    Path = path,
                    Name = name,
                    IsEpisode = topic is not null,
                    SeasonNumber = seasonNumber,
                    EpisodeNumber = episodeNumber,
                    SeriesTopic = topic,
                },
                cancellationToken).ConfigureAwait(false);

            var matches = results
                .Select(r => (Item: r, Url: GetWebVttUrl(r.SubtitleUrls)))
                .Where(r => r.Url is not null)
                .DistinctBy(r => r.Url)
                .Select(r => CreateInfo(r.Url!, r.Item.Topic, r.Item.OriginalTitle, r.Item.Channel, r.Item.Timestamp, language, false))
                .ToList();

            _logger.LogDebug("Subtitle search for {Path}: search '{Name}' (topic '{Topic}') found {Count} entries, {VttCount} with WebVTT", path, name, topic, results.Count, matches.Count);
            if (matches.Count > 0)
            {
                return matches;
            }
        }

        return [];
    }

    private IEnumerable<string?> GetSeriesTopics(SubtitleSearchRequest request)
    {
        // Same topic sources as the episode metadata provider: the MediathekView topic stored at the series, then the
        // series name and the folder name (the Jellyfin series name can differ from the topic, e.g. when it comes from TMDB).
        var episode = string.IsNullOrWhiteSpace(request.MediaPath) ? null : _libraryManager.FindByPath(request.MediaPath, false) as Episode;
        yield return episode?.Series?.GetProviderId(MediathekProviderConstants.TopicKey);
        yield return request.SeriesName;
        yield return MediathekMetadataResolver.GetSeriesFolderName(request.MediaPath);
    }

    private async Task<ResultItemDto?> GetEntryAsync(string? id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        try
        {
            return await _apiClient.GetEntryByIdAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (MediathekException ex)
        {
            _logger.LogWarning(ex, "Could not look up MediathekViewWeb entry {Id}", id);
            return null;
        }
    }

    private RemoteSubtitleInfo CreateInfo(string url, string? topic, string? title, string? channel, DateTimeOffset? date, string language, bool isExactMatch)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(language + "|" + url)), 0, 16);
        _urlCache.Set(id, new CachedSubtitle(url, language), new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(6), Size = 1 });

        return new RemoteSubtitleInfo
        {
            Id = id,
            ProviderName = Name,
            Name = string.IsNullOrWhiteSpace(topic) ? title : $"{topic} - {title}",
            Format = SubtitleFormat,
            ThreeLetterISOLanguageName = language,
            Author = channel,
            DateCreated = date?.UtcDateTime,
            IsHashMatch = isExactMatch,
        };
    }

    private sealed record CachedSubtitle(string Url, string Language);
}
