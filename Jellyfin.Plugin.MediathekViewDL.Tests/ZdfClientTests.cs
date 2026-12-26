using System.Net;
using Broadcasters.Api;
using Broadcasters.Api.Zdf;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Reads real answers of the ZDF, shortened to what the plugin looks at. See <c>TestData/Zdf</c>.
/// </summary>
public class ZdfClientTests
{
    private readonly FakeZdf _zdf = new();
    private readonly ZdfClient _client;

    public ZdfClientTests() => _client = new ZdfClient(new HttpClient(_zdf), Mock.Of<ILogger<ZdfClient>>());

    [Fact]
    public async Task GetProgrammeAsync_ShouldReadAllVersions()
    {
        // Act
        var programme = await _client.GetProgrammeAsync("bieke-100", CancellationToken.None);

        // Assert: the second server is left out
        Assert.Equal(("Bieke", null, 3, 4), (programme!.Title, programme.Type, programme.Season, programme.Episode));
        Assert.Equal(["deu", "deu ad", "nld ov"], programme.Versions.Select(Describe).Order(StringComparer.Ordinal));
        Assert.All(programme.Versions, version => Assert.Equal([3, 2, 1], version.VideoUrls.Select(video => video.Quality)));
        Assert.EndsWith("_a3a4_6628k_p61v17.mp4", programme.Versions.Single(version => version.IsOriginal).VideoUrls[0].Url, StringComparison.Ordinal);
        var subtitle = Assert.Single(programme.Subtitles);
        Assert.Equal((SubtitleType.WEBVTT, "deu", SubtitleKind.HearingImpaired), (subtitle.Type, subtitle.Language, subtitle.Kind));
        Assert.Equal("/mediathekV2/document/bieke-100", Assert.Single(_zdf.Requests));
    }

    [Fact]
    public async Task GetProgrammeAsync_ShouldPut4KFirst()
    {
        // Arrange
        _zdf.Change = answer => answer.Replace("\"veryhigh\"", "\"uhd\"", StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("bieke-100", CancellationToken.None);

        // Assert
        Assert.Equal(3, programme!.Versions.Count);
        Assert.All(programme.Versions, version => Assert.Equal([4, 3, 2, 1], version.VideoUrls.Select(video => video.Quality)));
    }

    [Theory]
    [InlineData("5418", ResultGroupType.Movie)]
    [InlineData("2620", null)] // a documentary can have such a page, too
    public async Task GetProgrammeAsync_ShouldFindTheVideo_OfTheFilm(string length, ResultGroupType? expected)
    {
        // Arrange
        _zdf.Change = answer => answer.Replace("\"length\": 5418", $"\"length\": {length}", StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("der-froschkoenig-movie-100", CancellationToken.None);

        // Assert
        Assert.Equal(("Der Froschkönig", expected, TimeSpan.FromSeconds(int.Parse(length))), (programme!.Title, programme.Type, programme.Duration));
        Assert.NotEmpty(programme.Versions);
        Assert.Equal(["/mediathekV2/document/der-froschkoenig-movie-100", "/mediathekV2/document/SCMS_ab753f21-8931-4452-be8b-c6ca6da98182"], _zdf.Requests);
    }

    [Theory]
    [InlineData("\"ot\"", "\"nld\"", "\"deu\"", "und")] // several languages, one of them German
    [InlineData("\"ot\"", "\"nld\"", "null", "und")]
    [InlineData("\"ot\"", "\"nld\"", "\"swe\"", "swe")]
    public async Task GetProgrammeAsync_ShouldNotGuess_TheLanguageOfTheOriginal(string kind, string language, string named, string expected)
    {
        // Arrange
        _zdf.Change = answer => answer.Replace(language, named, StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("bieke-100", CancellationToken.None);

        // Assert
        Assert.Contains(kind, await File.ReadAllTextAsync(FakeZdf.GetPath("single-bells-bieke.json")), StringComparison.Ordinal);
        Assert.Equal(expected, programme!.Versions.Single(version => version.IsOriginal).Language);
    }

    [Theory]
    [InlineData("none", true, null)]
    [InlineData("fsk6", true, null)]
    [InlineData("fsk12", true, 12)]
    [InlineData("fsk16", true, 16)]
    [InlineData("fsk16", false, null)] // it would not come at night, either
    public async Task GetProgrammeAsync_ShouldTellWhyThereIsNoVideo(string fsk, bool isChecked, int? expected)
    {
        // Arrange
        _zdf.Change = answer => answer.Replace("\"fsk\": \"none\"", $"\"fsk\": \"{fsk}\", \"fskCheck\": {(isChecked ? "true" : "false")}", StringComparison.Ordinal).Replace("video/mp4", "none", StringComparison.Ordinal);

        // Act
        var exception = await Record.ExceptionAsync(() => _client.GetProgrammeAsync("bieke-100", CancellationToken.None));

        // Assert
        Assert.Equal(expected, (exception as AgeRestrictionException)?.Age);
    }

    [Fact]
    public async Task GetProgrammeAsync_ShouldTellNoAnswer_FromNoProgramme()
    {
        // Arrange
        async Task<int?> AskAsync(HttpStatusCode code, string content = "")
        {
            _zdf.Failure = () => new HttpResponseMessage(code) { Content = new StringContent(content) };
            return (await _client.GetProgrammeAsync("id", CancellationToken.None))?.Versions.Count;
        }

        // Act
        var gone = await AskAsync(HttpStatusCode.NotFound);
        var broken = await AskAsync(HttpStatusCode.BadGateway);
        var noJson = await AskAsync(HttpStatusCode.OK, "<html>");
        var empty = await AskAsync(HttpStatusCode.OK, "{}");
        var list = await AskAsync(HttpStatusCode.OK, "{\"document\": []}"); // some pages have that

        // Assert
        Assert.Equal((0, null, null, 0, 0), (gone, broken, noJson, empty, list));
    }

    [Fact]
    public async Task GetProgrammeAsync_ShouldTell_WhenItAskedTooOften()
    {
        // Arrange
        _zdf.Failure = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(string.Empty) };

        // Act / Assert
        await Assert.ThrowsAsync<BroadcasterBusyException>(() => _client.GetProgrammeAsync("bieke-100", CancellationToken.None));
    }

    [Theory]
    [InlineData("https://www.zdf.de/video/serien/single-bells-104/bieke-100", "bieke-100")]
    [InlineData("https://www.zdf.de/filme/der-froschkoenig-movie-100", "der-froschkoenig-movie-100")]
    [InlineData("https://www.3sat.de/film/almania/highbrandt-100.html", "highbrandt-100")]
    [InlineData("https://www.zdfheute.de/politik/studie-boersenstrompreis-100.html", null)]
    [InlineData("https://www.zdf.de/live-tv", null)]
    [InlineData("https://notzdf.de/video/bieke-100", null)]
    [InlineData(null, null)]
    public void GetProgramme_ShouldReadTheId(string? url, string? expected)
    {
        // Act / Assert
        Assert.Equal(expected, ZdfPageUrl.GetProgramme(url));
    }

    private static string Describe(ProgrammeVersion version) => $"{version.Language}{(version.IsOriginal ? " ov" : string.Empty)}{(version.HasAudioDescription ? " ad" : string.Empty)}";

    /// <summary>
    /// Answers with the files in <c>TestData/Zdf</c>, or that there is no such page.
    /// </summary>
    internal sealed class FakeZdf : HttpMessageHandler
    {
        public Func<string, string> Change { get; set; } = answer => answer;

        public Func<HttpResponseMessage>? Failure { get; set; }

        public List<string> Requests { get; } = [];

        public static string GetPath(string file) => Path.Combine(AppContext.BaseDirectory, "TestData", "Zdf", file);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!.PathAndQuery);
            }

            if (Failure is not null)
            {
                return Failure();
            }

            var file = request.RequestUri!.Segments[^1] switch
            {
                "bieke-100" => "single-bells-bieke.json",
                "der-froschkoenig-movie-100" => "froschkoenig-seite.json",
                "SCMS_ab753f21-8931-4452-be8b-c6ca6da98182" => "froschkoenig.json",
                _ => null,
            };
            return file is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Change(await File.ReadAllTextAsync(GetPath(file), cancellationToken))) };
        }
    }
}
