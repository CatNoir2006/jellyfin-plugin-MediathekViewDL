using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Provides series metadata from MediathekViewWeb: the topic as name and the broadcaster as studio.
/// </summary>
public class MediathekSeriesProvider : IRemoteMetadataProvider<Series, SeriesInfo>, IHasOrder
{
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekSeriesProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekSeriesProvider"/> class.
    /// </summary>
    /// <param name="resolver">The metadata resolver.</param>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekSeriesProvider(IMediathekMetadataResolver resolver, IHttpClientFactory httpClientFactory, ILogger<MediathekSeriesProvider> logger)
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
    public async Task<MetadataResult<Series>> GetMetadata(SeriesInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Series>();
        var providerIds = MediathekProviderHelper.Copy(info.ProviderIds);
        var metadata = await _resolver.ResolveSeriesAsync(
            info.Name,
            info.Path,
            providerIds,
            !MediathekProviderHelper.HasForeignProviderId(providerIds),
            cancellationToken).ConfigureAwait(false);

        if (metadata is null)
        {
            _logger.LogDebug("No MediathekViewWeb topic found for series {Name}", info.Name);
            return result;
        }

        result.Item = CreateSeries(metadata);
        result.HasMetadata = true;
        result.ResultLanguage = MediathekProviderConstants.ResultLanguage;
        return result;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeriesInfo searchInfo, CancellationToken cancellationToken)
    {
        var results = await _resolver.SearchSeriesAsync(searchInfo.Name, cancellationToken).ConfigureAwait(false);
        return results.Select(r =>
        {
            var searchResult = new RemoteSearchResult
            {
                Name = string.IsNullOrWhiteSpace(r.Channel) ? r.Topic : $"{r.Topic} ({r.Channel})",
                SearchProviderName = MediathekProviderConstants.ProviderName,
            };
            searchResult.TrySetProviderId(MediathekProviderConstants.TopicKey, r.Topic);
            return searchResult;
        }).ToList();
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        return _httpClientFactory.CreateClient(NamedClient.Default).GetAsync(url, cancellationToken);
    }

    /// <summary>
    /// Creates the series item for the resolved topic.
    /// </summary>
    /// <param name="metadata">The resolved topic.</param>
    /// <returns>The series.</returns>
    internal static Series CreateSeries(MediathekSeriesMetadata metadata)
    {
        var series = new Series { Name = metadata.Topic };
        if (!string.IsNullOrWhiteSpace(metadata.Channel))
        {
            series.Studios = [metadata.Channel];
        }

        series.TrySetProviderId(MediathekProviderConstants.TopicKey, metadata.Topic);
        return series;
    }
}
