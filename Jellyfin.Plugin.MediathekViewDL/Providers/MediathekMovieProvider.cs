using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Provides movie metadata from MediathekViewWeb.
/// </summary>
public class MediathekMovieProvider : IRemoteMetadataProvider<Movie, MovieInfo>, IHasOrder
{
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekMovieProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekMovieProvider"/> class.
    /// </summary>
    /// <param name="resolver">The metadata resolver.</param>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekMovieProvider(IMediathekMetadataResolver resolver, IHttpClientFactory httpClientFactory, ILogger<MediathekMovieProvider> logger)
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
    public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Movie>();
        var metadata = await _resolver.ResolveItemAsync(CreateLookup(info), cancellationToken).ConfigureAwait(false);
        if (metadata is null)
        {
            _logger.LogDebug("No MediathekViewWeb metadata found for movie {Path}", info.Path);
            return result;
        }

        var movie = new Movie();
        MediathekProviderHelper.Apply(movie, metadata, useBroadcastDate: false);

        result.Item = movie;
        result.HasMetadata = true;
        result.ResultLanguage = MediathekProviderConstants.ResultLanguage;
        result.QueriedById = metadata.Source != MediathekMetadataSource.Search;
        return result;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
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
    /// Creates the lookup for a film.
    /// </summary>
    /// <param name="info">What Jellyfin knows about it.</param>
    /// <returns>The lookup.</returns>
    internal static MediathekItemLookup CreateLookup(MovieInfo info)
    {
        var providerIds = MediathekProviderHelper.Copy(info.ProviderIds);
        return new MediathekItemLookup
        {
            Path = info.Path,
            Name = info.Name,
            IsEpisode = false,
            ProviderIds = providerIds,
            AllowSearch = !MediathekProviderHelper.HasForeignProviderId(providerIds),
        };
    }
}
