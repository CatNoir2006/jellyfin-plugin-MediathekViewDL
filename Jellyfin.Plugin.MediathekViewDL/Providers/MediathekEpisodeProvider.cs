using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Provides episode metadata from MediathekViewWeb.
/// </summary>
public class MediathekEpisodeProvider : IRemoteMetadataProvider<Episode, EpisodeInfo>, IHasOrder
{
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekEpisodeProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekEpisodeProvider"/> class.
    /// </summary>
    /// <param name="resolver">The metadata resolver.</param>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekEpisodeProvider(IMediathekMetadataResolver resolver, IHttpClientFactory httpClientFactory, ILogger<MediathekEpisodeProvider> logger)
    {
        _resolver = resolver;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public int Order => MediathekProviderConstants.DefaultOrder;

    /// <inheritdoc />
    public async Task<MetadataResult<Episode>> GetMetadata(EpisodeInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Episode>();
        var metadata = await _resolver.ResolveItemAsync(CreateLookup(info), cancellationToken).ConfigureAwait(false);
        if (metadata is null)
        {
            _logger.LogDebug("No MediathekViewWeb metadata found for episode {Path}", info.Path);
            return result;
        }

        var episode = new Episode();
        MediathekProviderHelper.Apply(episode, metadata, useBroadcastDate: true);
        if (metadata.SeasonNumber.HasValue && metadata.EpisodeNumber.HasValue)
        {
            episode.ParentIndexNumber = metadata.SeasonNumber;
            episode.IndexNumber = metadata.EpisodeNumber;
        }

        result.Item = episode;
        result.HasMetadata = true;
        result.ResultLanguage = MediathekProviderConstants.ResultLanguage;
        result.QueriedById = metadata.Source != MediathekMetadataSource.Search;
        return result;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(EpisodeInfo searchInfo, CancellationToken cancellationToken)
    {
        var lookup = CreateLookup(searchInfo) with { AllowSearch = true };
        var results = await _resolver.SearchItemsAsync(lookup, cancellationToken).ConfigureAwait(false);
        return results.Select(MediathekProviderHelper.ToSearchResult).ToList();
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        return _httpClientFactory.CreateClient(NamedClient.Default).GetAsync(url, cancellationToken);
    }

    /// <summary>
    /// Creates the lookup for an episode.
    /// </summary>
    /// <param name="info">What Jellyfin knows about it.</param>
    /// <returns>The lookup.</returns>
    internal static MediathekItemLookup CreateLookup(EpisodeInfo info)
    {
        var seriesTopic = info.SeriesProviderIds is not null
            && info.SeriesProviderIds.TryGetValue(MediathekProviderConstants.TopicKey, out var topic)
            && !string.IsNullOrWhiteSpace(topic)
                ? topic
                : MediathekMetadataResolver.GetSeriesFolderName(info.Path);

        var providerIds = MediathekProviderHelper.Copy(info.ProviderIds);
        return new MediathekItemLookup
        {
            Path = info.Path,
            Name = info.Name,
            SeasonNumber = info.ParentIndexNumber,
            EpisodeNumber = info.IndexNumber,
            IsEpisode = true,
            SeriesTopic = seriesTopic,
            ProviderIds = providerIds,
            AllowSearch = !MediathekProviderHelper.HasForeignProviderId(providerIds),
        };
    }
}
