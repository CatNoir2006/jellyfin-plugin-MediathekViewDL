using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Broadcasters.Api;
using Broadcasters.Api.Ard;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Reads real answers of the ARD, shortened to what the plugin looks at. See <c>TestData/Ard</c>.
/// </summary>
public class ArdClientTests
{
    private readonly FakeArd _ard = new();
    private readonly ArdClient _client;

    public ArdClientTests() => _client = new ArdClient(new HttpClient(_ard), Mock.Of<ILogger<ArdClient>>());

    [Theory]
    [InlineData("toene.json", "deu, deu ad, deu ks, fra ov")]
    [InlineData("prinzessin-aus-glas.json", "deu, deu ad, deu dgs")]
    [InlineData("schlittenfahrt.json", "deu, fra ov")] // the stream is only called "ov"
    public async Task GetProgrammeAsync_ShouldReadAllVersions(string file, string expected)
    {
        // Arrange
        _ard.Answers["id"] = file;

        // Act
        var programme = await _client.GetProgrammeAsync("id", CancellationToken.None);

        // Assert
        Assert.Equal(expected.Split(", "), programme!.Versions.Select(Describe).Order(StringComparer.Ordinal));
        Assert.All(programme.Versions, version => Assert.Equal([3, 2, 1], version.VideoUrls.Select(video => video.Quality)));
        Assert.All(programme.Versions, version => Assert.All(version.VideoUrls, video => Assert.EndsWith(".mp4", video.Url, StringComparison.Ordinal)));
        Assert.Equal("/page-gateway/pages/ard/item/id?embedded=false&mcV6=true", Assert.Single(_ard.Requests));
    }

    [Fact]
    public async Task GetProgrammeAsync_ShouldReadWhatAllVersionsShare()
    {
        // Arrange
        _ard.Answers["id"] = "toene.json";

        // Act
        var programme = await _client.GetProgrammeAsync("id", CancellationToken.None);

        // Assert
        Assert.Equal(("Die leisen und die großen Töne", ResultGroupType.Movie, TimeSpan.FromSeconds(5718)), (programme!.Title, programme.Type, programme.Duration));
        var subtitle = Assert.Single(programme.Subtitles);
        Assert.Equal((SubtitleType.WEBVTT, "deu"), (subtitle.Type, subtitle.Language));
        Assert.EndsWith(".vtt", subtitle.Url, StringComparison.Ordinal);
        Assert.Contains("1920x1080", programme.Versions[0].VideoUrls[0].Url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("deu", "und")] // several languages, one of them German
    [InlineData(null, "und")]
    [InlineData("swe", "swe")]
    public async Task GetProgrammeAsync_ShouldNotGuess_TheLanguageOfTheOriginal(string? named, string expected)
    {
        // Arrange
        _ard.Answers["id"] = "schlittenfahrt.json";
        _ard.Change = answer => answer.Replace("\"ovLanguageCode\": \"fra\"", $"\"ovLanguageCode\": {(named is null ? "null" : $"\"{named}\"")}", StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("id", CancellationToken.None);

        // Assert
        Assert.Equal(["deu", expected], programme!.Versions.Select(version => version.Language).Order());
    }

    [Theory]
    [InlineData("EXTRA_TRAILER", "SINGLE", "Trailer: Der Film", "", 1, ResultGroupType.Trailer)]
    [InlineData("EXTRA_MAKING_OF", "INFINITE_SERIES", "Making-of", "", 15, ResultGroupType.Extra)]
    [InlineData("EXTRA_OUTTAKES", "SEASON_SERIES", "Outtakes", "", 5, ResultGroupType.Extra)]
    [InlineData("EXTRA_BONUS_CONTENT", "SINGLE", "Bonus", "", 5, ResultGroupType.Extra)]
    [InlineData("EPISODE", "SINGLE", "Wintertochter", "", 88, ResultGroupType.Movie)]
    [InlineData("EPISODE", "SINGLE", "Ceasefire", "Kurzfilm Deutschland 2025", 29, ResultGroupType.Movie)]
    [InlineData("EPISODE", "SINGLE", "Ein Porträt", "", 44, null)]
    [InlineData("EPISODE", "INFINITE_SERIES", "Dampfnudelblues", "Spielfilm Deutschland 2013\\n\\nNachdem Franz", 86, ResultGroupType.Movie)]
    [InlineData("EPISODE", "INFINITE_SERIES", "Rotkäppchen", "DEFA-Märchenfilm DDR 1962 +++  Rotkäppchen lebt", 67, ResultGroupType.Movie)]
    [InlineData("EPISODE", "INFINITE_SERIES", "Die Sterntaler", "Die elfjährige Mina fasst sich ein Herz!", 59, null)]
    [InlineData("EPISODE", "INFINITE_SERIES", "Hier und heute", "Der Spielfilm ist 2026 wieder gefragt", 90, null)]
    [InlineData("EPISODE", "INFINITE_SERIES", "Daheim in den Bergen (5) - Väter", "Spielfilm Deutschland 2021", 88, null)] // the fifth of a series
    [InlineData("EPISODE", "SEASON_SERIES", "Zimmer mit Stall (4)", "Spielfilm Deutschland 2019", 88, null)]
    [InlineData("SECTION", "INFINITE_SERIES", "Das komplette Spiel", "", 98, null)]
    public async Task GetProgrammeAsync_ShouldTellWhatItIs(string type, string show, string title, string description, int minutes, ResultGroupType? expected)
    {
        // Arrange
        _ard.Answers["id"] = "trailer-no-angels.json";
        _ard.Change = answer => Set(Set(Set(Set(answer, "coreAssetType", $"\"{type}\""), "synopsis", $"\"{description}\""), "title", $"\"{title}\""), "durationSeconds", $"{minutes * 60}")
            .Replace("SEASON_SERIES", show, StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("id", CancellationToken.None);

        // Assert
        Assert.Equal((title, expected), (programme!.Title, programme.Type));

        static string Set(string answer, string name, string value) => new Regex($"\"{name}\": (\"[^\"]*\"|\\d+)").Replace(answer, _ => $"\"{name}\": {value}", 1);
    }

    [Theory]
    [InlineData("SEASON_SERIES", "[\"1\"]", 1)]
    [InlineData("SEASON_SERIES", "[\"1\", \"2\"]", null)]
    [InlineData("SEASON_SERIES", "null", null)]
    [InlineData("INFINITE_SERIES", "[\"1\"]", null)]
    public async Task GetProgrammeAsync_ShouldOnlyKnowTheSeason_WhenThereIsOne(string show, string seasons, int? expected)
    {
        // Arrange
        _ard.Answers["id"] = "trailer-no-angels.json";
        _ard.Change = answer => answer.Replace("\"SEASON_SERIES\"", $"\"{show}\", \"availableSeasons\": {seasons}", StringComparison.Ordinal);

        // Act
        var programme = await _client.GetProgrammeAsync("id", CancellationToken.None);

        // Assert
        Assert.Equal(expected, programme!.OnlySeason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetProgrammeAsync_ShouldTellWhyThereIsNoVideo(bool isBlocked)
    {
        // Arrange: not for the young, or not in this country
        _ard.Answers["id"] = "schlittenfahrt.json";
        _ard.Change = answer => Regex.Replace(answer, "\"mediaCollection\": \\{.*?\\n      \\}", "\"mediaCollection\": null", RegexOptions.Singleline)
            .Replace("\"blockedByFsk\": false", $"\"blockedByFsk\": {(isBlocked ? "true" : "false")}", StringComparison.Ordinal);

        // Act
        ArdProgramme? programme = null;
        var exception = await Record.ExceptionAsync(async () => programme = await _client.GetProgrammeAsync("id", CancellationToken.None));

        // Assert
        Assert.Equal(isBlocked, exception is AgeRestrictionException);
        Assert.Equal(isBlocked, programme is null);
        Assert.Empty(programme?.Versions ?? []);
    }

    [Fact]
    public async Task GetProgrammeAsync_ShouldTellNoAnswer_FromNoProgramme()
    {
        // Arrange
        async Task<int?> AskAsync(HttpStatusCode code, string content = "")
        {
            _ard.Failure = () => new HttpResponseMessage(code) { Content = new StringContent(content) };
            return (await _client.GetProgrammeAsync("id", CancellationToken.None))?.Versions.Count;
        }

        // Act
        var (gone, broken, noJson, empty) = (await AskAsync(HttpStatusCode.NotFound), await AskAsync(HttpStatusCode.BadGateway), await AskAsync(HttpStatusCode.OK, "<html>"), await AskAsync(HttpStatusCode.OK, "{}"));

        // Assert
        Assert.Equal((0, null, null, 0), (gone, broken, noJson, empty));
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData(120, 120)]
    public async Task GetProgrammeAsync_ShouldTellHowLongToWait_WhenItAskedTooOften(int? retryAfter, int expected)
    {
        // Arrange
        _ard.Failure = () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(string.Empty) };
            response.Headers.RetryAfter = retryAfter is { } seconds ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) : null;
            return response;
        };

        // Act
        var exception = await Assert.ThrowsAsync<BroadcasterBusyException>(() => _client.GetProgrammeAsync("id", CancellationToken.None));

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(expected), exception.RetryAfter);
    }

    private static string Describe(ArdVersion version) =>
        $"{version.Language}{(version.IsOriginal ? " ov" : string.Empty)}{(version.HasAudioDescription ? " ad" : string.Empty)}{(version.HasClearLanguage ? " ks" : string.Empty)}{(version.HasSignLanguage ? " dgs" : string.Empty)}";

    /// <summary>
    /// Answers with the files in <c>TestData/Ard</c>, or that there is no such page.
    /// </summary>
    internal sealed class FakeArd : HttpMessageHandler
    {
        /// <summary>
        /// Gets the files by the ID of the page.
        /// </summary>
        public Dictionary<string, string> Answers { get; } = [];

        public Func<string, string> Change { get; set; } = answer => answer;

        public Func<HttpResponseMessage>? Failure { get; set; }

        public List<string> Requests { get; } = [];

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

            return Answers.TryGetValue(request.RequestUri!.Segments[^1], out var file)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Change(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Ard", file), cancellationToken))) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) };
        }
    }
}
