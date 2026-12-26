using System.Net;
using System.Net.Http.Headers;
using Broadcasters.Api;
using Broadcasters.Api.Arte;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Reads real answers of arte, shortened to what the plugin looks at. See <c>TestData/Arte</c>.
/// </summary>
public class ArteClientTests
{
    private const string Beforeigners = "129848-012-A";
    private const string Stream = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/b4e381c5-ca97-413b-b214-450f6faefca4/";
    private const string PagePlaylist = Stream + "de/XQ+KS+CHEV1/129848-012-A.m3u8";
    private readonly FakeArte _arte = new();
    private readonly ArteClient _client;

    public ArteClientTests() => _client = new ArteClient(new HttpClient(_arte), Mock.Of<ILogger<ArteClient>>());

    [Fact]
    public async Task GetVersionsAsync_ShouldReadBothPages()
    {
        // Arrange
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de.json";
        _arte.Answers["/api/player/v2/config/fr/129848-012-A"] = "beforeigners-fr.json";

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert
        Assert.Equal(
            [
                "de VA-STA deu", "de VF-STF fra", "de VO-STF nor", "de VO-STE[ESP] nor", "de VO-STE[POL] nor", "de VO-STE[ITA] nor",
                "fr VF-STF fra", "fr VO-STF nor", "fr VA-STA deu", "fr VO-STE[ESP] nor", "fr VO-STE[POL] nor", "fr VO-STE[ITA] nor",
            ],
            versions!.Select(version => $"{version.Page} {version.Code} {version.Language}"));
        Assert.Equal(
            new ArteProgrammeVersion(
                "VO-STE[ITA]",
                "nor",
                Stream + "VO-STE%5BITA%5D/XQ+KS+CHEV1/129848-012-A.m3u8",
                PagePlaylist,
                "de",
                "https://www.arte.tv/de/videos/129848-012-A/beforeigners-moerderische-zeiten-staffel-2-6-6/",
                "Beforeigners - Mörderische Zeiten - Staffel 2 (6/6)",
                null,
                versions![5].Description,
                TimeSpan.FromSeconds(3044)),
            versions[5]);
        Assert.StartsWith("In einer nahen Zukunft", versions[5].Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetVersionsAsync_ShouldTakeEachVersionFromItsOwnStream()
    {
        // Arrange: older programmes have a stream for every version
        _arte.Answers["/api/player/v2/config/de/127515-003-A"] = "several-streams-de.json";

        // Act
        var versions = await _client.GetVersionsAsync("127515-003-A", CancellationToken.None);

        // Assert
        Assert.Equal(["VA", "VOF", "VOF-STE[ANG]", "VOF-STE[ESP]", "VOF-STE[POL]", "VOF-STE[ITA]"], versions!.Select(version => version.Code));
        Assert.Equal(6, versions!.Select(version => version.VideoUrl.Split('/')[7]).Distinct().Count());
        Assert.All(versions!, version => Assert.Contains($"/{Uri.EscapeDataString(version.Code)}/", version.VideoUrl, StringComparison.Ordinal));
        Assert.All(versions!, version => Assert.Equal(("Die Barockerinnen (3/3)", "Auf Europas Wegen"), (version.Title, version.Subtitle)));
    }

    [Theory]
    [InlineData("120415-017-A", "no-rights.json")] // expired
    [InlineData("132132-001-A", "announced.json")]
    [InlineData("122685-001-A", "excerpt.json")] // announced, with an excerpt to watch
    [InlineData("129848-011-A", "beforeigners-de.json")] // the answer is about another programme
    [InlineData("000000-000-A", null)] // unknown
    public async Task GetVersionsAsync_ShouldReturnNothing_WhenTheProgrammeCannotBeWatched(string programme, string? answer)
    {
        // Arrange
        if (answer is not null)
        {
            _arte.Answers[$"/api/player/v2/config/de/{programme}"] = answer;
        }

        // Act
        var versions = await _client.GetVersionsAsync(programme, CancellationToken.None);

        // Assert
        Assert.NotNull(versions);
        Assert.Empty(versions);
    }

    [Theory]
    [InlineData("\"live\": false", "\"live\": true", 0)]
    [InlineData("\"live\": false", "\"live\": null", 6)]
    [InlineData("\"stickers\": []", "\"stickers\": [{ \"code\": \"TRAILER\" }]", 0)]
    [InlineData("\"VO-STF\"", "\"VOEU[ALL]-STF\"", 5)] // mixed languages, there is no playlist of its own
    [InlineData("\"VO-STF\"", "\"liveDE\"", 5)]
    [InlineData("/Generate/", "/Other/", 0)] // another kind of address
    [InlineData("\"streams\"", "\"others\"", 0)]
    [InlineData("\"metadata\"", "\"others\"", 0)]
    public async Task GetVersionsAsync_ShouldLeaveOutWhatItCannotUse(string text, string replacement, int expected)
    {
        // Arrange
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de.json";
        _arte.Change = answer => answer.Replace(text, replacement, StringComparison.Ordinal);

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert
        Assert.Equal(expected, versions!.Count);
    }

    [Theory]
    [InlineData("no", "nor")]
    [InlineData("", "und")] // music
    [InlineData("mul", "und")]
    [InlineData("ko", "kor")]
    public async Task GetVersionsAsync_ShouldNameTheOriginalLanguage(string audioLanguage, string expected)
    {
        // Arrange
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de.json";
        _arte.Change = answer => answer.Replace("\"audioLanguage\": \"no\"", $"\"audioLanguage\": \"{audioLanguage}\"", StringComparison.Ordinal);

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert
        Assert.Equal(expected, versions!.Single(version => version.Code == "VO-STF").Language);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.OK, false)] // but nothing the plugin can read, e.g. a page about maintenance
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Gone, true)]
    public async Task GetVersionsAsync_ShouldTellWhetherAskingAgainCanHelp(HttpStatusCode status, bool isAnswer)
    {
        // Arrange
        _arte.Failure = () => new HttpResponseMessage(status) { Content = new StringContent("<html>") };

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert
        Assert.Equal(isAnswer ? 0 : null, versions?.Count);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 6)] // the French page shows it nevertheless
    public async Task GetVersionsAsync_ShouldTell_WhenArteOnlyShowsTheProgrammeAtNight(bool isOnTheFrenchPage, int expected)
    {
        // Arrange
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de-without-video.json";
        _arte.Change = answer => answer.Replace("\"error\": null", "\"error\": { \"code\": \"ERROR_AGE_RESTRICTION_16\", \"message\": \"Es ist nur von 22 bis 6 Uhr verfügbar.\" }", StringComparison.Ordinal);
        if (isOnTheFrenchPage)
        {
            _arte.Answers["/api/player/v2/config/fr/129848-012-A"] = "beforeigners-fr.json";
        }

        // Act
        IReadOnlyList<ArteProgrammeVersion>? versions = [];
        var exception = await Record.ExceptionAsync(async () => versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None));

        // Assert
        Assert.Equal((!isOnTheFrenchPage, expected), (exception is AgeRestrictionException, versions!.Count));
    }

    [Theory]
    [InlineData(90, 90)]
    [InlineData(0, 60)]
    [InlineData(null, 60)]
    public async Task GetVersionsAsync_ShouldTellHowLongToWait_WhenArteWasAskedTooOften(int? named, int expected)
    {
        // Arrange
        _arte.Failure = () =>
        {
            var answer = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("429 - Too Many Requests") };
            answer.Headers.RetryAfter = named is { } seconds ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) : null;
            return answer;
        };

        // Act
        var exception = await Assert.ThrowsAsync<BroadcasterBusyException>(() => _client.GetVersionsAsync(Beforeigners, CancellationToken.None));

        // Assert
        Assert.Equal(expected, exception.RetryAfter.TotalSeconds);
        Assert.Single(_arte.Requests);
    }

    [Fact]
    public async Task GetVersionsAsync_ShouldReturnNull_WhenOnlyOnePageCanBeRead()
    {
        // Arrange
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-page.m3u8";
        _arte.Answers["/api/player/v2/config/fr/129848-012-A"] = "beforeigners-fr.json";

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert: otherwise the programme would get its French title
        Assert.Null(versions);
    }

    [Fact]
    public async Task GetVersionsAsync_ShouldReturnNull_WhenItTakesTooLong()
    {
        // Arrange
        _arte.Hangs = true;
        var client = new ArteClient(new HttpClient(_arte), Mock.Of<ILogger<ArteClient>>()) { RequestTimeout = TimeSpan.FromMilliseconds(50) };

        // Act
        var versions = await client.GetVersionsAsync(Beforeigners, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.Null(versions);
        Assert.Single(_arte.Requests);
    }

    [Fact]
    public async Task Client_ShouldNotCountACancellationAsFailure()
    {
        // Arrange
        _arte.Hangs = true;
        using var cancellation = new CancellationTokenSource();
        var versions = _client.GetVersionsAsync(Beforeigners, cancellation.Token);
        var subtitles = _client.GetSubtitlesAsync(PagePlaylist, cancellation.Token);

        // Act
        await cancellation.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => versions);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => subtitles);
    }

    [Fact]
    public async Task GetVersionsAsync_ShouldReturnNull_WhenThereIsNoConnection()
    {
        // Arrange
        _arte.Failure = () => throw new HttpRequestException("no route to host");

        // Act
        var versions = await _client.GetVersionsAsync(Beforeigners, CancellationToken.None);

        // Assert
        Assert.Null(versions);
    }

    [Fact]
    public async Task GetSubtitlesAsync_ShouldTellWhatTheyAreFor()
    {
        // Arrange
        _arte.Answers[new Uri(PagePlaylist).AbsolutePath] = "beforeigners-page.m3u8";

        // Act
        var subtitles = await _client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None);

        // Assert: the last track repeats the French one for players that must not leave it out
        Assert.Equal(
            ["deu Forced", "fra Forced", "fra Full", "spa Full", "pol Full", "ita Full"],
            subtitles!.Select(subtitle => $"{subtitle.Language} {subtitle.Kind}"));

        // The same address MediathekView has for the Italian version
        Assert.Equal(
            "https://arte-cmafhls.akamaized.net/am/cmaf/129000/129800/129848-012-A/2026111805DC66CB726DED918A574E74E2CA87574C/medias/129848-012-A_st_VO-ITA_44083265_7983144_20261118054812.vtt",
            subtitles![5].Url);
        Assert.All(subtitles, subtitle => Assert.Equal(SubtitleType.WEBVTT, subtitle.Type));
    }

    [Fact]
    public async Task GetSubtitlesAsync_ShouldKnowThoseForTheHardOfHearing()
    {
        // Arrange
        _arte.Answers[new Uri(PagePlaylist).AbsolutePath] = "hearing-impaired-page.m3u8";

        // Act
        var subtitles = await _client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None);

        // Assert
        Assert.Equal(
            ["deu Forced", "deu HearingImpaired", "fra HearingImpaired", "eng Full", "spa Full", "pol Full", "ita Full"],
            subtitles!.Select(subtitle => $"{subtitle.Language} {subtitle.Kind}"));
    }

    [Theory]
    [InlineData("LANGUAGE=\"it\"", "LANGUAGE=\"mul\"", 5)]
    [InlineData("TYPE=SUBTITLES", "TYPE=AUDIO", 0)]
    [InlineData(".m3u8\"", ".m3u8?token=1\"", 6)]
    [InlineData("URI=\"https://arte-cmafhls", "URI=\"http://arte-cmafhls", 0)]
    public async Task GetSubtitlesAsync_ShouldLeaveOutWhatItCannotUse(string text, string replacement, int expected)
    {
        // Arrange
        _arte.Answers[new Uri(PagePlaylist).AbsolutePath] = "beforeigners-page.m3u8";
        _arte.Change = playlist => playlist.Replace(text, replacement, StringComparison.Ordinal);

        // Act
        var subtitles = await _client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None);

        // Assert
        Assert.Equal(expected, subtitles!.Count);
        Assert.All(subtitles, subtitle => Assert.EndsWith(".vtt", subtitle.Url, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 0)] // waiting for it would not help
    [InlineData(HttpStatusCode.Gone, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    public async Task GetSubtitlesAsync_ShouldTellWhetherAskingAgainCanHelp(HttpStatusCode status, int? expected)
    {
        // Arrange
        _arte.Failure = () => new HttpResponseMessage(status) { Content = new StringContent(string.Empty) };

        // Act
        var subtitles = await _client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None);

        // Assert
        Assert.Equal(expected, subtitles?.Count);
    }

    [Fact]
    public async Task GetSubtitlesAsync_ShouldReturnNull_WhenItTakesTooLong()
    {
        // Arrange
        _arte.Hangs = true;
        var client = new ArteClient(new HttpClient(_arte), Mock.Of<ILogger<ArteClient>>()) { RequestTimeout = TimeSpan.FromMilliseconds(50) };

        // Act
        var subtitles = await client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.Null(subtitles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSubtitlesAsync_ShouldReturnNull_WhenThereIsNoAnswer(bool isTimeout)
    {
        // Arrange
        _arte.Failure = () => throw (isTimeout ? new TaskCanceledException("timeout") : new HttpRequestException("no route to host"));

        // Act
        var subtitles = await _client.GetSubtitlesAsync(PagePlaylist, CancellationToken.None);

        // Assert
        Assert.Null(subtitles);
    }

    [Theory]
    [InlineData("", "deu dubbed")] // as it is
    [InlineData("Französisch (Klare Sprache)", "fra dubbed")] // whichever is marked, not the first one
    [InlineData("LANGUAGE=\"ru\",NAME=\"Russisch (Original)\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.vo-rus\"", "rus original")]
    [InlineData("LANGUAGE=\"fr\",NAME=\"Französisch\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.vof-fra\"", "fra original")]
    [InlineData("LANGUAGE=\"de\",NAME=\"Deutsch\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.voa-deu\"", "deu original")]
    [InlineData("LANGUAGE=\"und\",NAME=\"Mandarin (Original)\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.vo-und\"", "und original")]
    [InlineData("LANGUAGE=\"mul\",NAME=\"Mehrsprachig (Original)\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.vo-mul\"", "und original")]
    [InlineData("LANGUAGE=\"de\",NAME=\"Deutsch (Audiodeskription)\",DEFAULT=YES,CHARACTERISTICS=\"tv.arte.audio.version.vaaud-deu,public.accessibility.describes-video\"", "deu dubbed description")]
    [InlineData("LANGUAGE=\"it\",NAME=\"Italienisch\",AUTOSELECT=YES", "ita dubbed")] // the only one, without a mark and arte's own words
    [InlineData("-", "und dubbed")] // no soundtrack named at all
    public async Task GetFirstSoundtrackAsync_ShouldReadTheOneThatStarts(string track, string expected)
    {
        // Arrange
        _arte.Answers[new Uri(PagePlaylist).AbsolutePath] = "beforeigners-page.m3u8";
        _arte.Change = playlist =>
        {
            var lines = playlist.Split('\n').ToList();
            if (track == "Französisch (Klare Sprache)")
            {
                return string.Join('\n', lines.Select(line => line.Contains($"NAME=\"{track}\"", StringComparison.Ordinal) ? line.Replace("DEFAULT=NO", "DEFAULT=YES", StringComparison.Ordinal) : line.Replace("DEFAULT=YES", "DEFAULT=NO", StringComparison.Ordinal)));
            }

            if (track.Length > 0)
            {
                lines.RemoveAll(line => line.Contains("TYPE=AUDIO", StringComparison.Ordinal));
                lines.Add(track == "-" ? string.Empty : $"#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"audio_0\",{track},URI=\"https://example.org/a.m3u8\"");
            }

            return string.Join('\n', lines);
        };

        // Act
        var sound = (await _client.GetFirstSoundtrackAsync(PagePlaylist, CancellationToken.None))!.Soundtrack;

        // Assert
        Assert.Equal(expected, $"{sound!.Language} {(sound.IsOriginal ? "original" : "dubbed")}{(sound.HasAudioDescription ? " description" : string.Empty)}");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)] // asking again would not help
    [InlineData(HttpStatusCode.Gone, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.OK, false)] // an error page
    [InlineData(null, false)]
    public async Task GetFirstSoundtrackAsync_ShouldTellWhetherAskingAgainCanHelp(HttpStatusCode? status, bool isGone)
    {
        // Arrange
        _arte.Failure = () => status is { } code ? new HttpResponseMessage(code) { Content = new StringContent("<html>") } : throw new HttpRequestException("no route to host");

        // Act
        var answer = await _client.GetFirstSoundtrackAsync(PagePlaylist, CancellationToken.None);

        // Assert
        Assert.Equal(isGone, answer is { Soundtrack: null });
        Assert.Equal(!isGone, answer is null);
    }

    [Fact]
    public async Task GetFirstSoundtrackAsync_ShouldReturnNull_WhenTheEncodingIsUnknown()
    {
        // Arrange
        _arte.Failure = () =>
        {
            var content = new StringContent("#EXTM3U");
            content.Headers.ContentType!.CharSet = "klingon";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };

        // Act & Assert
        Assert.Null(await _client.GetFirstSoundtrackAsync(PagePlaylist, CancellationToken.None));
    }

    [Fact]
    public async Task GetFirstSoundtrackAsync_ShouldReturnNull_WhenItTakesTooLong()
    {
        // Arrange
        _arte.Hangs = true;
        var client = new ArteClient(new HttpClient(_arte), Mock.Of<ILogger<ArteClient>>()) { RequestTimeout = TimeSpan.FromMilliseconds(50) };

        // Act & Assert
        Assert.Null(await client.GetFirstSoundtrackAsync(PagePlaylist, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// Answers with files from <c>TestData/Arte</c>, and with 404 to everything else.
    /// </summary>
    internal sealed class FakeArte : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = [];

        public Func<string, string> Change { get; set; } = answer => answer;

        public Func<HttpResponseMessage>? Failure { get; set; }

        public bool Hangs { get; set; }

        /// <summary>
        /// Gets the paths that answer with an error of the server.
        /// </summary>
        public HashSet<string> Broken { get; } = [];

        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add(path);
            }

            if (Hangs)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (Failure is not null)
            {
                return Failure();
            }

            if (Broken.Contains(path))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent(string.Empty) };
            }

            if (!Answers.TryGetValue(path, out var file))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"code\":404,\"message\":\"Not Found\"}") };
            }

            var content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Arte", file), cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Change(content)) };
        }
    }
}
