using System.Net;
using Broadcasters.Api.Pictures;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Reads real answers of the broadcasters, shortened to what the plugin looks at. See <c>TestData/Pictures</c>.
/// </summary>
public class PictureClientTests
{
    private const string Arte = "https://www.arte.tv/de/videos/133252-014-A/karambolage/";
    private const string Ard = "https://www.ardmediathek.de/video/Y3JpZDovL3N3ci5kZS9hZXgvbzIzNjMxMTI";
    private const string Zdf = "https://www.zdf.de/video/serien/single-bells-104/bieke-100";
    private const string Kika = "https://www.kika.de/tiere-bis-unters-dach/videos/boeller-alarm-102";
    private readonly FakeBroadcasters _broadcasters = new();
    private readonly List<IPictureClient> _clients;

    public PictureClientTests()
    {
        var http = new HttpClient(_broadcasters);
        _clients =
        [
            new ArtePictureClient(http),
            new ArdPictureClient(http),
            new ZdfPictureClient(http),
            new KikaPictureClient(http),
        ];
    }

    [Theory]
    [InlineData(Arte, PictureSubject.Programme, "Scene 3840x2160")]
    [InlineData(Arte, PictureSubject.Series, "")]
    [InlineData(Ard, PictureSubject.Programme, "Scene 3840x2160")]
    [InlineData(Ard, PictureSubject.Season, "Poster 1920x2560, Poster 1920x1920, Titled 3840x2160, Scene 3840x1680")]
    [InlineData(Ard, PictureSubject.Series, "Poster 1920x2560, Poster 1920x1920, Titled 3840x2160, Scene 3840x1680")]
    [InlineData(Zdf, PictureSubject.Programme, "Scene 2400x1350")]
    [InlineData(Zdf, PictureSubject.Season, "Poster 1152x1296, Poster 960x1280, Titled 3840x2160, Scene 3840x2160, Logo 760x340")]
    [InlineData(Zdf, PictureSubject.Series, "Poster 1152x1296, Poster 960x1280, Titled 3840x2160, Scene 3840x2160, Logo 760x340")]
    [InlineData(Kika, PictureSubject.Programme, "Scene 1920x1080")]
    [InlineData(Kika, PictureSubject.Season, "Poster 1280x1707, Scene 1920x1080, Poster 1280x1707, Scene 1920x1080, Logo 1920x1080")]
    [InlineData(Kika, PictureSubject.Series, "Poster 1280x1707, Scene 1920x1080, Logo 1920x1080")]
    public async Task GetPicturesAsync_ShouldFindTheLargestOfEachKind(string page, PictureSubject subject, string expected)
    {
        // Act
        var pictures = await GetAsync(page, subject);

        // Assert
        Assert.Equal(expected, string.Join(", ", pictures.Select(picture => $"{picture.Kind} {picture.Width}x{picture.Height}")));
        Assert.All(pictures, picture => Assert.DoesNotContain("{width}", picture.Url, StringComparison.Ordinal));
        Assert.All(pictures, picture => Assert.DoesNotContain("**", picture.Url, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Arte, PictureSubject.Programme, "/aWqnmWmZadMaXzMydihG23/1280x720")]
    [InlineData(Ard, PictureSubject.Series, "w=960&ch=788bf42c14e6d7a7")]
    [InlineData(Zdf, PictureSubject.Series, "~640x720?")]
    [InlineData(Kika, PictureSubject.Season, "staffel-zwoelf-100-resimage_v-tportrait34_w-960.jpg?")]
    public async Task GetPicturesAsync_ShouldRespectTheLimit(string page, PictureSubject subject, string expected)
    {
        // Act
        var pictures = await GetAsync(page, subject, 1280);

        // Assert
        Assert.NotEmpty(pictures);
        Assert.All(pictures, picture => Assert.True(Math.Max(picture.Width, picture.Height!.Value) <= 1280));
        Assert.Contains(expected, pictures[0].Url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SINGLE", "Poster, Poster, Titled, Scene, Scene")]
    [InlineData("INFINITE_SERIES", "Scene")] // the poster of a collection
    public async Task GetPicturesAsync_ShouldOnlyTakeThePosterOfAFilm_ThatStandsAlone(string show, string expected)
    {
        // Arrange
        _broadcasters.Change = answer => answer.Replace("SEASON_SERIES", show, StringComparison.Ordinal);

        // Act
        var pictures = await GetAsync(Ard, PictureSubject.Programme);

        // Assert
        Assert.Equal(expected, string.Join(", ", pictures.Select(picture => picture.Kind)));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"document\": [], \"stageHeader\": [], \"widgets\": [], \"data\": null}")]
    public async Task GetPicturesAsync_ShouldFindNothing_OnAPageWithoutPictures(HttpStatusCode code, string content)
    {
        // Arrange
        _broadcasters.Failure = () => new HttpResponseMessage(code) { Content = new StringContent(content) };

        // Act
        var pictures = new List<Picture>();
        foreach (var page in new[] { Arte, Ard, Zdf, Kika })
        {
            foreach (var subject in Enum.GetValues<PictureSubject>())
            {
                pictures.AddRange(await GetAsync(page, subject));
            }
        }

        // Assert
        Assert.Empty(pictures);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    public async Task GetPicturesAsync_ShouldTell_WhenThereIsNoAnswer(HttpStatusCode code, string content)
    {
        // Arrange: then the pages of the other episodes need not be tried
        _broadcasters.Failure = () => new HttpResponseMessage(code) { Content = new StringContent(content) };

        // Act / Assert
        foreach (var page in new[] { Arte, Ard, Zdf, Kika })
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(page, PictureSubject.Programme));
        }
    }

    [Fact]
    public async Task GetPicturesAsync_ShouldFindHd_WhereTheZdfDoesNotListIt()
    {
        // Act
        var pictures = await GetAsync(Zdf, PictureSubject.Series, 1280);

        // Assert: Jellyfin takes no smaller one as a backdrop
        var scene = Assert.Single(pictures, picture => picture.Kind == PictureKind.Scene);
        Assert.Equal((1280, 720), (scene.Width, scene.Height));
        Assert.Contains("~1280x720?", scene.Url, StringComparison.Ordinal);
    }

    private Task<IReadOnlyList<Picture>> GetAsync(string page, PictureSubject subject, int maxSize = int.MaxValue)
    {
        var client = Assert.Single(_clients, client => client.GetProgramme(page) is not null);
        return client.GetPicturesAsync(client.GetProgramme(page)!, subject, 12, maxSize, CancellationToken.None);
    }

    private sealed class FakeBroadcasters : HttpMessageHandler
    {
        public Func<string, string> Change { get; set; } = answer => answer;

        public Func<HttpResponseMessage>? Failure { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                return Failure();
            }

            var file = request.RequestUri!.AbsolutePath switch
            {
                "/api/player/v2/config/de/133252-014-A" => "arte.json",
                "/page-gateway/pages/ard/item/Y3JpZDovL3N3ci5kZS9hZXgvbzIzNjMxMTI" => "ard-item.json",
                "/page-gateway/pages/ard/grouping/Y3JpZDovL3N3ci5kZS81NzI0MDMy" => "ard-series.json",
                "/mediathekV2/document/bieke-100" => "zdf-episode.json",
                "/mediathekV2/document/single-bells-104" => "zdf-series.json",
                "/_next-api/proxy/v1/videos/boeller-alarm-102" => "kika-video.json",
                "/_next-api/proxy/v1/brands/tiere-bis-unters-dach-100" => "kika-series.json",
                "/_next-api/proxy/v1/brands/tiere-bis-unters-dach-100/seasons" => "kika-seasons.json",
                _ => null,
            };
            return file is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Change(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Pictures", file), cancellationToken))) };
        }
    }
}
