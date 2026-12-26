using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Pictures;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Provides the pictures of the broadcasters for episodes, films, seasons, series and extras.
/// </summary>
/// <remarks>
/// The page of the programme leads to them. A series has no page of its own here, but each of its episodes knows it. For extras,
/// Jellyfin only asks when the user looks for a picture.
/// </remarks>
public class MediathekImageProvider : IRemoteImageProvider, IHasOrder
{
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IReadOnlyList<IPictureClient> _clients;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekImageProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekImageProvider"/> class.
    /// </summary>
    /// <param name="resolver">Finds the page of an item.</param>
    /// <param name="clients">Ask the broadcasters.</param>
    /// <param name="configurationProvider">The configuration.</param>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekImageProvider(IMediathekMetadataResolver resolver, IEnumerable<IPictureClient> clients, IConfigurationProvider configurationProvider, IHttpClientFactory httpClientFactory, ILogger<MediathekImageProvider> logger)
    {
        _resolver = resolver;
        _clients = clients.ToList();
        _configurationProvider = configurationProvider;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public int Order => MediathekProviderConstants.DefaultOrder;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => item is Episode or Movie or Season or Series || item?.ExtraType is not null;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item switch
    {
        Series => [ImageType.Primary, ImageType.Backdrop, ImageType.Thumb, ImageType.Logo],
        Season => [ImageType.Primary, ImageType.Backdrop, ImageType.Thumb],
        Movie { ExtraType: null } => [ImageType.Primary, ImageType.Backdrop, ImageType.Thumb],
        _ => [ImageType.Primary],
    };

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);

        var subject = item switch
        {
            Series => PictureSubject.Series,
            Season => PictureSubject.Season,
            _ => PictureSubject.Programme,
        };
        var maxSize = _configurationProvider.ConfigurationOrNull?.Pictures.MaxSize ?? int.MaxValue;
        var supported = GetSupportedImages(item).ToHashSet();
        try
        {
            // The page of an older episode can be gone.
            foreach (var page in await GetPagesAsync(item, cancellationToken).ConfigureAwait(false))
            {
                if (_clients.FirstOrDefault(client => client.GetProgramme(page) is not null) is { } client
                    && await client.GetPicturesAsync(client.GetProgramme(page)!, subject, (item as Season)?.IndexNumber, maxSize, cancellationToken).ConfigureAwait(false) is { Count: > 0 } pictures)
                {
                    // Jellyfin takes the first one of each type: a poster if there is one, but not for an episode.
                    return pictures
                        .OrderBy(picture => !supported.Contains(ImageType.Backdrop) && picture.Kind == PictureKind.Poster)
                        .SelectMany(picture => GetTypes(picture.Kind).Where(supported.Contains).Select(type => new RemoteImageInfo
                        {
                            ProviderName = Name,
                            Url = picture.Url,
                            Type = type,
                            Width = picture.Width,
                            Height = picture.Height,
                        }))
                        .ToList();
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning("No pictures for '{Name}': {Error}", item.Name, ex.Message);
        }

        return [];
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        // Jellyfin's own client asks for JSON first. The ARD then sends a description in place of the picture, and keeps that for
        // everyone who asks for the same address later.
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("image/jpeg, image/png, image/*");
        var response = await _httpClientFactory.CreateClient(FileDownloader.HttpClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
        {
            // Jellyfin would save it as a picture. With this code it takes the next one.
            response.StatusCode = HttpStatusCode.NotFound;
        }

        return response;
    }

    private static ImageType[] GetTypes(PictureKind kind) => kind switch
    {
        PictureKind.Logo => [ImageType.Logo],
        PictureKind.Poster => [ImageType.Primary],
        PictureKind.Titled => [ImageType.Thumb, ImageType.Primary],
        _ => [ImageType.Primary, ImageType.Backdrop, ImageType.Thumb],
    };

    private async Task<IReadOnlyList<string>> GetPagesAsync(BaseItem item, CancellationToken cancellationToken)
    {
        if (item is Series or Season)
        {
            // A season without a folder of its own is only made up by Jellyfin.
            var found = await _resolver.ResolvePagesAsync(item.Path, cancellationToken).ConfigureAwait(false);
            return found.Count > 0 ? found : GetPagesOfEpisodes(item);
        }

        if (item.GetProviderId(MediathekProviderConstants.WebsiteUrlKey) is { Length: > 0 } page)
        {
            return [page];
        }

        var lookup = item switch
        {
            Episode episode => MediathekEpisodeProvider.CreateLookup(new EpisodeInfo
            {
                Path = episode.Path,
                Name = episode.Name,
                ParentIndexNumber = episode.ParentIndexNumber,
                IndexNumber = episode.IndexNumber,
                ProviderIds = episode.ProviderIds,
                SeriesProviderIds = episode.Series?.ProviderIds ?? [],
            }),
            Movie { ExtraType: null } => MediathekMovieProvider.CreateLookup(new MovieInfo { Path = item.Path, Name = item.Name, ProviderIds = item.ProviderIds }),

            // "Trailer" would find any.
            _ => new MediathekItemLookup { Path = item.Path, Name = item.Name, AllowSearch = false },
        };
        return await _resolver.ResolveItemAsync(lookup, cancellationToken).ConfigureAwait(false) is { WebsiteUrl: { } address } ? [address] : [];
    }

    // Files the plugin did not load. Their episodes know the page once they have their metadata.
    private static List<string> GetPagesOfEpisodes(BaseItem item) => ((item as Series) ?? (item as Season)?.Series)?
        .GetRecursiveChildren()
        .OfType<Episode>()
        .Where(episode => item is Series || episode.ParentIndexNumber == item.IndexNumber)
        .OrderByDescending(episode => episode.PremiereDate)
        .Select(episode => episode.GetProviderId(MediathekProviderConstants.WebsiteUrlKey))
        .OfType<string>()
        .Take(MediathekMetadataResolver.MaxPages)
        .ToList() ?? [];
}
