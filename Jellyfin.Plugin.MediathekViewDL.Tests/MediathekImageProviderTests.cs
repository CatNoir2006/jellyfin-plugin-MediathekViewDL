using System.Net;
using Broadcasters.Api.Pictures;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Tells Jellyfin which pictures the broadcasters have for an item.
/// </summary>
public class MediathekImageProviderTests
{
    private const string Page = "https://www.zdf.de/video/serien/single-bells-104/bieke-100";
    private readonly Mock<IMediathekMetadataResolver> _resolverMock = new();
    private readonly Mock<IPictureClient> _clientMock = new();
    private readonly Mock<IHttpClientFactory> _httpClientFactoryMock = new();
    private readonly PluginConfiguration _configuration = new();
    private readonly MediathekImageProvider _provider;

    public MediathekImageProviderTests()
    {
        _resolverMock.Setup(x => x.ResolvePagesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _clientMock.Setup(x => x.GetProgramme(It.IsAny<string>())).Returns((string? page) => page?.Split('/')[^1]);
        SetUp(PictureSubject.Programme, PictureKind.Scene);
        SetUp(PictureSubject.Season, PictureKind.Poster, PictureKind.Logo);
        SetUp(PictureSubject.Series, PictureKind.Poster, PictureKind.Titled, PictureKind.Scene, PictureKind.Logo);
        _provider = new MediathekImageProvider(_resolverMock.Object, [_clientMock.Object], Mock.Of<IConfigurationProvider>(provider => provider.ConfigurationOrNull == _configuration), _httpClientFactoryMock.Object, Mock.Of<ILogger<MediathekImageProvider>>());
    }

    [Fact]
    public async Task GetImages_ShouldOfferTheScene_ForAnEpisode()
    {
        // Arrange
        var episode = new Episode { Path = "/serien/S03E04.mkv" };
        episode.SetProviderId(MediathekProviderConstants.WebsiteUrlKey, Page);

        // Act
        var images = await GetAsync(episode);

        // Assert: the page is known already
        Assert.Equal(["Primary Programme-Scene"], images);
        _resolverMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)] // "Trailer" would find any
    public async Task GetImages_ShouldFindThePage_OfAFilmOrAnExtra(bool isExtra, bool allowsSearch)
    {
        // Arrange
        BaseItem item = isExtra ? new Video { ExtraType = ExtraType.Trailer } : new Movie();
        (item.Path, item.Name) = ("/filme/Trailer.mkv", "Trailer");
        _resolverMock
            .Setup(x => x.ResolveItemAsync(It.Is<MediathekItemLookup>(lookup => lookup.Path == item.Path && lookup.AllowSearch == allowsSearch), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediathekItemMetadata { Name = "Film", OriginalTitle = "Film", WebsiteUrl = Page });

        // Act
        var images = await GetAsync(item);

        // Assert
        Assert.Equal(isExtra ? ["Primary Programme-Scene"] : ["Primary Programme-Scene", "Backdrop Programme-Scene", "Thumb Programme-Scene"], images);
    }

    [Fact]
    public async Task GetImages_ShouldOfferEverything_ForASeries()
    {
        // Arrange: the page of the newest episode is gone
        _resolverMock.Setup(x => x.ResolvePagesAsync("/serien/Single Bells", It.IsAny<CancellationToken>())).ReturnsAsync(["https://www.zdf.de/video/gone-100", Page]);
        _clientMock.Setup(x => x.GetPicturesAsync("gone-100", It.IsAny<PictureSubject>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        // Act
        var images = await GetAsync(new Series { Path = "/serien/Single Bells" });

        // Assert: Jellyfin takes the first one of each type
        Assert.Equal(["Primary Series-Poster", "Thumb Series-Titled", "Backdrop Series-Scene", "Logo Series-Logo"], images.DistinctBy(image => image.Split(' ')[0]).OrderBy(image => image.Split('-')[1] switch { "Poster" => 0, "Titled" => 1, "Scene" => 2, _ => 3 }));
        Assert.Equal(7, images.Count);
    }

    [Fact]
    public async Task GetImages_ShouldAskForTheSeason()
    {
        // Arrange
        _resolverMock.Setup(x => x.ResolvePagesAsync("/serien/Single Bells/Staffel 3", It.IsAny<CancellationToken>())).ReturnsAsync([Page]);

        // Act
        var images = await GetAsync(new Season { Path = "/serien/Single Bells/Staffel 3", IndexNumber = 3 });

        // Assert: a season has no logo
        Assert.Equal(["Primary Season-Poster"], images);
        _clientMock.Verify(x => x.GetPicturesAsync("bieke-100", PictureSubject.Season, 3, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true, "Primary Programme-Scene")]
    [InlineData(false, "Primary Programme-Poster")]
    public async Task GetImages_ShouldNotTakeAPoster_ForAnEpisode(bool isEpisode, string expected)
    {
        // Arrange
        SetUp(PictureSubject.Programme, PictureKind.Poster, PictureKind.Scene);
        BaseItem item = isEpisode ? new Episode() : new Movie();
        item.SetProviderId(MediathekProviderConstants.WebsiteUrlKey, Page);

        // Act
        var images = await GetAsync(item);

        // Assert: it stays in the list
        Assert.Equal(expected, images[0]);
        Assert.Contains("Primary Programme-Poster", images);
    }

    [Fact]
    public async Task GetImages_ShouldNotTryTheOtherPages_WithoutAnAnswer()
    {
        // Arrange: each one could take as long as the timeout
        _resolverMock.Setup(x => x.ResolvePagesAsync("/serien/Single Bells", It.IsAny<CancellationToken>())).ReturnsAsync(["https://www.zdf.de/video/silent-100", Page]);
        _clientMock.Setup(x => x.GetPicturesAsync("silent-100", It.IsAny<PictureSubject>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());

        // Act
        var images = await GetAsync(new Series { Path = "/serien/Single Bells" });

        // Assert
        Assert.Empty(images);
        _clientMock.Verify(x => x.GetPicturesAsync("bieke-100", It.IsAny<PictureSubject>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, int.MaxValue)]
    [InlineData(1920, 1920)]
    public async Task GetImages_ShouldRespectTheSetting(int? setting, int expected)
    {
        // Arrange
        _configuration.Pictures = new() { MaxSize = setting };
        var episode = new Episode();
        episode.SetProviderId(MediathekProviderConstants.WebsiteUrlKey, Page);

        // Act
        await GetAsync(episode);

        // Assert
        _clientMock.Verify(x => x.GetPicturesAsync("bieke-100", PictureSubject.Programme, null, expected, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("image/jpeg", HttpStatusCode.OK)]
    [InlineData("application/json", HttpStatusCode.NotFound)] // the ARD, if somebody asked for it before
    public async Task GetImageResponse_ShouldAskForAPicture_AndTakeNothingElse(string type, HttpStatusCode expected)
    {
        // Arrange
        var handler = new FakeServer(type);
        _httpClientFactoryMock.Setup(x => x.CreateClient(FileDownloader.HttpClientName)).Returns(new HttpClient(handler));

        // Act
        using var response = await _provider.GetImageResponse("https://api.ardmediathek.de/image", CancellationToken.None);

        // Assert
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("image/jpeg, image/png, image/*", handler.Accept);
    }

    [Fact]
    public void Supports_ShouldCoverAllItems_ButNoOthers()
    {
        // Arrange: Jellyfin asks with empty items, to list the provider in the settings of a library
        BaseItem[] items = [new Episode(), new Movie(), new Season(), new Series(), new Video { ExtraType = ExtraType.Interview }];

        // Act / Assert
        Assert.All(items, item => Assert.True(_provider.Supports(item)));
        Assert.All(items, item => Assert.Contains(ImageType.Primary, _provider.GetSupportedImages(item)));
        Assert.False(_provider.Supports(new Video()));
    }

    private void SetUp(PictureSubject subject, params PictureKind[] kinds) => _clientMock
        .Setup(x => x.GetPicturesAsync("bieke-100", subject, It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(kinds.Select(kind => new Picture($"{subject}-{kind}", kind, 1920, 1080)).ToList());

    private async Task<List<string>> GetAsync(BaseItem item) => (await _provider.GetImages(item, CancellationToken.None)).Select(image => $"{image.Type} {image.Url}").ToList();

    private sealed class FakeServer(string type) : HttpMessageHandler
    {
        public string? Accept { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Accept = request.Headers.Accept.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", null, type) });
        }
    }
}
