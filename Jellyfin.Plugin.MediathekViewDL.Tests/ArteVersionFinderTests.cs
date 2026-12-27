using Broadcasters.Api;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediaBrowser.Controller;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// One entry in MediathekView is enough: arte names the other languages, the subtitles and the language of the original.
/// </summary>
public sealed class ArteVersionFinderTests : IDisposable
{
    private const string Stream = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/b4e381c5-ca97-413b-b214-450f6faefca4/";
    private const string OldFile = "https://arteptweb-a.akamaihd.net/am/ptweb/129000/129800/129848-012-A_EQ_0_{0}_11555648_MP4-1500_AMM-PTWEB.mp4";
    private const string Name = "S02E06 - Mörderische Zeiten";
    private readonly ArteClientTests.FakeArte _arte = new();
    private readonly ArteClient _client;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly FakeClock _clock = new();
    private readonly ArteVersionFinder _finder;
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Beforeigners", Download = new DownloadSettings { SearchArteLanguages = true } };
    private bool _downloadSubtitles;
    private readonly ResultItemDto _german = CreateEntry("de", "VA-STA", "Beforeigners - Mörderische Zeiten - Staffel 2 (6/6)", "beforeigners-moerderische-zeiten-staffel-2-6-6");
    private readonly ResultItemDto _polish = CreateEntry("pl", "VO-STE[POL]", "Przybysze (6/6) - Sezon 2 (Originalversion mit Untertitel)", "przybysze-6-6");

    public ArteVersionFinderTests()
    {
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de.json";
        _arte.Answers["/api/player/v2/config/fr/129848-012-A"] = "beforeigners-fr.json";
        _arte.Answers[new Uri(Stream).AbsolutePath + "de/XQ+KS+CHEV1/129848-012-A.m3u8"] = "beforeigners-page.m3u8";
        _client = new ArteClient(new HttpClient(_arte), Mock.Of<ILogger<ArteClient>>());
        _finder = new ArteVersionFinder(_client, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);
    }

    public void Dispose() => _cache.Dispose();

    [Theory]
    [InlineData("", SubtitleLanguageSelection.GermanAndAudio, ".mkv .deu.forced.vtt .fra.vtt .fra.forced.vtt; .fra.mka; .nor.mka")]
    [InlineData("", SubtitleLanguageSelection.German, ".mkv .deu.forced.vtt; .fra.mka; .nor.mka")]
    [InlineData("", SubtitleLanguageSelection.All, ".mkv .deu.forced.vtt .fra.vtt .spa.vtt .pol.vtt .ita.vtt .fra.forced.vtt; .fra.mka; .nor.mka")]
    [InlineData("deu", SubtitleLanguageSelection.GermanAndAudio, ".mkv .deu.forced.vtt")]
    [InlineData("deu,und", SubtitleLanguageSelection.GermanAndAudio, ".mkv .deu.forced.vtt; .nor.mka")] // the original, whatever its language is
    [InlineData("nor,fra", SubtitleLanguageSelection.GermanAndAudio, ".mkv .deu.forced.vtt .fra.vtt .fra.forced.vtt; .fra.mka")]
    [InlineData("nor", SubtitleLanguageSelection.All, ".mkv .deu.forced.vtt .fra.vtt .spa.vtt .pol.vtt .ita.vtt .fra.forced.vtt")]
    public async Task Subscription_ShouldLoadEveryLanguage_FromASingleEntry(string languages, SubtitleLanguageSelection subtitles, string expected)
    {
        // Arrange
        SetSettings(new DownloadSettings { SearchArteLanguages = true, SubtitleLanguages = subtitles }, languages);

        // Act
        var german = await GetFilesAsync(_german);
        var polish = await GetFilesAsync(_polish);

        // Assert: it does not matter which one the search finds
        Assert.Equal(expected.Split("; ").Order(), german.Order());
        Assert.Equal(expected.Split("; ").Order(), polish.Order());
    }

    [Fact]
    public async Task Entries_ShouldHaveTheGermanTitle_EvenBeforeTheGermanVideo()
    {
        // Arrange: arte has the German page, but only the French one has a video
        _arte.Answers["/api/player/v2/config/de/129848-012-A"] = "beforeigners-de-without-video.json";
        SetSettings(new DownloadSettings { SearchArteLanguages = true }, string.Empty);

        // Act
        var files = await GetFilesAsync(_polish);
        var entries = await CompleteAsync(_polish);

        // Assert: the German version will have the same name, and only its sound is missing then
        Assert.Contains(files, file => file.StartsWith(".mkv", StringComparison.Ordinal));
        Assert.All(entries, entry => Assert.Equal(
            ("Beforeigners - Mörderische Zeiten - Staffel 2 (6/6)", "https://www.arte.tv/de/videos/129848-012-A/beforeigners-moerderische-zeiten-staffel-2-6-6/", "ARTE.FR"),
            (entry.Title, entry.WebsiteUrl, entry.Channel)));
        Assert.All(entries, entry => Assert.StartsWith("In einer nahen Zukunft", entry.Description, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VA-STA", ".fra.mka .deu.forced.vtt .fra.vtt .fra.forced.vtt; .nor.mka")] // the video is there, the subtitles come with the first soundtrack
    [InlineData("VF-STF", ".mkv .deu.forced.vtt .fra.vtt .fra.forced.vtt; .nor.mka")]
    [InlineData("VO-STE[POL]", ".mkv .deu.forced.vtt .fra.vtt .fra.forced.vtt; .fra.mka")] // the same soundtrack as all other originals
    public async Task Subscription_ShouldNotLoadAgain_WhatItLoadedFromMediathekView(string code, string expected)
    {
        // Arrange: loaded before, from an entry with an MP4 file
        var entry = CreateEntry("de", code, "Beforeigners - Mörderische Zeiten - Staffel 2 (6/6)", "beforeigners") with { VideoUrls = [new VideoUrlDto { Url = string.Format(System.Globalization.CultureInfo.InvariantCulture, OldFile, code), Quality = 3 }] };
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, entry.Id, It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        var files = await GetFilesAsync(entry);

        // Assert
        Assert.Equal(expected.Split("; ").Order(), files.Order());
    }

    [Fact]
    public async Task Subscription_ShouldRecognizeTheAddress_WhenTheIdOfTheEntryChanged()
    {
        // Arrange
        var entry = _german with { Id = "new", VideoUrls = [new VideoUrlDto { Url = "https://arteptweb-a.akamaihd.net/am/129848-012-A_EQ_0_VA-STA_1_AMM.mp4", Quality = 3 }] };
        _historyMock
            .Setup(x => x.ContainsAsync(_subscription.Id, It.IsAny<string?>(), It.Is<IEnumerable<string>>(urls => urls.Contains(entry.VideoUrls[0].Url))))
            .ReturnsAsync(true);

        // Act
        var files = await GetFilesAsync(entry);

        // Assert
        Assert.DoesNotContain(files, file => file.StartsWith(".mkv", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)] // a subscription from before the setting existed
    public async Task Subscription_ShouldNotAskArte_WhenTheOptionIsOff(bool? option)
    {
        // Arrange
        SetSettings(new DownloadSettings { SearchArteLanguages = option }, string.Empty);

        // Act
        var files = await GetFilesAsync(_german);

        // Assert
        Assert.Equal([".mkv"], files);
        Assert.Empty(_arte.Requests);
    }

    [Fact]
    public async Task Subscription_ShouldNotAskForSubtitles_WhenTheyAreOff()
    {
        // Act
        var files = await GetFilesAsync(_german, downloadSubtitles: false);

        // Assert
        Assert.Equal([".fra.mka", ".mkv", ".nor.mka"], files.Order());
        Assert.Equal(2, _arte.Requests.Count);
    }

    [Fact]
    public async Task CompleteAsync_ShouldReplaceTheEntries_AndKeepTheirIds()
    {
        // Arrange
        var other = _german with { Id = "tatort", WebsiteUrl = "https://www.ardmediathek.de/video/129848-012-A" };

        // Act
        var entries = await CompleteAsync(other, _polish, _german, _german with { Id = "without", WebsiteUrl = null });

        // Assert: in the place of the first one
        Assert.Equal(
            ["tatort", "VA-STA", "arte:129848-012-A:VF-STF", "arte:129848-012-A:VO-STF", "arte:129848-012-A:VO-STE[ESP]", "VO-STE[POL]", "arte:129848-012-A:VO-STE[ITA]", "without"],
            entries.Select(entry => entry.Id));
        var versions = entries.Skip(1).Take(6).ToList();
        Assert.Equal(["deu", "fra", "nor", "nor", "nor", "nor"], versions.Select(entry => entry.Language));
        Assert.All(versions, entry => Assert.Equal((_german.Title, _german.WebsiteUrl), (entry.Title, entry.WebsiteUrl)));
        Assert.Equal([3, 2, 1], versions[4].VideoUrls.Select(video => video.Quality));
        Assert.All(versions[4].VideoUrls, video => Assert.Equal(Stream + "VO-STE%5BPOL%5D/XQ+KS+CHEV1/129848-012-A.m3u8", video.Url));
        Assert.Same(_polish, Assert.Single(versions[4].Replaces));
        Assert.StartsWith("In einer nahen Zukunft", versions[4].Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_ShouldUseTheFrenchPage_WhenThereIsNoGermanOne()
    {
        // Arrange
        _arte.Answers.Remove("/api/player/v2/config/de/129848-012-A");

        // Act
        var entries = await CompleteAsync(_polish);

        // Assert
        Assert.All(entries, entry => Assert.Equal("Beforeigners - Saison 2 (6/6)", entry.Title));
    }

    [Fact]
    public async Task CompleteAsync_ShouldTakeEachLanguageFromItsOwnPage_WhenThePagesHaveOtherCuts()
    {
        // Arrange
        _arte.Change = answer => answer.Contains("\"language\": \"fr\"", StringComparison.Ordinal)
            ? answer.Replace("b4e381c5", "f0000000", StringComparison.Ordinal).Replace("\"seconds\": 3044", "\"seconds\": 3100", StringComparison.Ordinal)
            : answer;

        // Act
        var entries = await CompleteAsync(_german);

        // Assert
        Assert.Equal(["ARTE.DE 3044", "ARTE.FR 3100", "ARTE.DE 3044"], entries.Take(3).Select(entry => $"{entry.Channel} {entry.Duration.TotalSeconds}"));
        Assert.Contains("f0000000", entries[1].VideoUrls[0].Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_ShouldKnowTheVersion_OfAPlaylistWithoutACode()
    {
        // Arrange: it starts with the first version of the page, here the Norwegian one
        _arte.Change = answer => answer.Replace("\"VA-STA\"", "\"VO-STA\"", StringComparison.Ordinal).Replace("\"audioLanguage\": \"de\"", "\"audioLanguage\": \"no\"", StringComparison.Ordinal);
        var entry = _german with { VideoUrls = [new VideoUrlDto { Url = Stream + "de/XQ+KS+CHEV1/129848-012-A.m3u8", Quality = 2 }] };

        // Act
        var entries = await CompleteAsync(entry);

        // Assert
        Assert.Equal(("VA-STA", "nor"), (entries[0].Id, entries[0].Language));
        Assert.EndsWith("/VO-STA/XQ+KS+CHEV1/129848-012-A.m3u8", entries[0].VideoUrls[0].Url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("VF", "arte", 6)] // French, but with another code: arte's French version takes its place
    [InlineData("VE[ESP]", "listed", 7)] // a language arte does not offer any more
    [InlineData("VFAUD", "listed", 7)] // and an audio description is something else than French
    public async Task CompleteAsync_ShouldOnlyKeepLanguagesArteDoesNotHave(string code, string expected, int count)
    {
        // Arrange
        var entry = CreateEntry("fr", code, "Beforeigners - Saison 2 (6/6)", "beforeigners-saison-2-6-6");

        // Act
        var entries = await CompleteAsync(entry);

        // Assert
        Assert.Equal(count, entries.Count);
        Assert.Equal(expected == "listed", entries.Contains(entry));
        Assert.Equal(expected == "arte" ? "VF-STF" : null, entries.Where(e => e.Replaces.Contains(entry)).Select(e => ArteVersion.ReadCode(e.VideoUrls[0].Url)).SingleOrDefault());
    }

    [Fact]
    public async Task CompleteAsync_ShouldAskOnlyOnce()
    {
        // Act
        await CompleteAsync(_german);
        var entries = await CompleteAsync(_german, _polish);

        // Assert
        Assert.Equal(["/api/player/v2/config/de/129848-012-A", "/api/player/v2/config/fr/129848-012-A"], _arte.Requests);
        Assert.Equal(6, entries.Count);
    }

    [Fact]
    public async Task CompleteAsync_ShouldKeepTheEntries_WhenArteDoesNotKnowTheProgramme()
    {
        // Arrange
        _arte.Answers.Clear();

        // Act
        var entries = await CompleteAsync(_german, _polish);

        // Assert
        Assert.Equal([_german, _polish], entries);
    }

    [Fact]
    public async Task CompleteAsync_ShouldLetTheEntriesWait_WhenArteCannotBeReached()
    {
        // Arrange
        _arte.Failure = () => throw new HttpRequestException("no route to host");
        var other = _german with { Id = "tatort", WebsiteUrl = "https://www.ardmediathek.de/video/129848-012-A" };

        // Act
        var forDownloads = await CompleteAsync(_german, other);
        var forTheChannel = await _finder.CompleteAsync([ResultGroupDto.FromSingleVersion(_german)], keepUnanswered: true, CancellationToken.None);
        _arte.Failure = null;
        var afterwards = await CompleteAsync(_german, other);

        // Assert: the failure is not remembered
        Assert.Equal([other], forDownloads);
        Assert.Equal([_german], Assert.Single(forTheChannel).Versions);
        Assert.Equal(7, afterwards.Count);
    }

    [Fact]
    public async Task CompleteAsync_ShouldStopAsking_AfterSomeFailures()
    {
        // Arrange
        _arte.Failure = () => throw new HttpRequestException("no route to host");

        // Act
        await CompleteAsync(CreateProgrammes(50));

        // Assert: up to four are asked at the same time
        Assert.InRange(_arte.Requests.Count, ArteVersionFinder.MaxFailures, ArteVersionFinder.MaxFailures + 3);
    }

    [Fact]
    public async Task CompleteAsync_ShouldLeaveArteAlone_WhenItWasAskedTooOften()
    {
        // Arrange
        var client = new Mock<IArteClient>();
        client.Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new BroadcasterBusyException(TimeSpan.FromMilliseconds(300)));
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);
        var groups = CreateProgrammes(50).Select(ResultGroupDto.FromSingleVersion).ToList();

        // Act: right away, and when it can be asked again
        await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);
        var first = client.Invocations.Count;
        var waiting = await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);
        var second = client.Invocations.Count;
        await Task.Delay(400);
        client.Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _clock.Now += TimeSpan.FromHours(25);
        var afterwards = await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);

        // Assert: up to four are asked at the same time, and no programme counts as failing
        Assert.InRange(first, 1, 4);
        Assert.Equal(first, second);
        Assert.Empty(waiting);
        Assert.Equal((second + 50, 50), (client.Invocations.Count, afterwards.Count));
        Assert.False(_cache.TryGetValue("MediathekViewDL.arte:" + ArteEpisodeUrl.GetProgramme(groups[0].Versions[0].WebsiteUrl) + ".failing", out _));
    }

    [Fact]
    public async Task CompleteAsync_ShouldLeaveArteAlone_EvenIfItStillAnswersAnotherRequest()
    {
        // Arrange: the first request is refused while three others are on their way
        var client = new Mock<IArteClient>();
        var asked = 0;
        client.Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(async () =>
        {
            if (Interlocked.Increment(ref asked) == 1)
            {
                throw new BroadcasterBusyException(TimeSpan.FromMinutes(1));
            }

            await Task.Delay(50);
            return [];
        });
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);

        // Act
        await finder.CompleteAsync(CreateProgrammes(50).Select(ResultGroupDto.FromSingleVersion).ToList(), keepUnanswered: false, CancellationToken.None);

        // Assert
        Assert.InRange(asked, 1, 4);
    }

    [Fact]
    public async Task CompleteAsync_ShouldNotWaitForEver_WhenOthersAlwaysAskBefore()
    {
        // Arrange: another subscription asks too often right before this one, day after day
        var client = new Mock<IArteClient>();
        client.Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new BroadcasterBusyException(TimeSpan.FromMilliseconds(200)));
        client.Setup(x => x.GetVersionsAsync("129848-012-A", It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);
        var groups = CreateProgrammes(9).Select(ResultGroupDto.FromSingleVersion).ToList();
        var shown = new List<int>();

        // Act: the first question works, so arte counts as available
        for (var day = 0; day < 2; day++)
        {
            await finder.CompleteAsync([ResultGroupDto.FromSingleVersion(_german)], keepUnanswered: false, CancellationToken.None);
            await finder.CompleteAsync(groups[8..], keepUnanswered: false, CancellationToken.None);
            shown.Add((await finder.CompleteAsync(groups[..3], keepUnanswered: false, CancellationToken.None)).Count);
            await Task.Delay(300);
            _clock.Now += TimeSpan.FromHours(25);
        }

        // Assert: after a day, the entries of MediathekView are better than nothing
        Assert.Equal([0, 3], shown);
    }

    [Fact]
    public async Task Channel_ShouldNotWaitForArte_ForLong()
    {
        // Arrange
        _arte.Hangs = true;
        var processor = CreateProcessor([_german]);
        processor.ChannelPatience = TimeSpan.FromMilliseconds(100);

        // Act: arte is fast again when the list is loaded the next time
        var shown = await processor.GetChannelItemsAsync(_subscription, CancellationToken.None).ToListAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        _arte.Hangs = false;
        processor.ChannelPatience = TimeSpan.FromMinutes(1);
        var afterwards = await processor.GetChannelItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(_german.Id, Assert.Single(shown).Entry.Id);
        Assert.True(afterwards.Count > 1);
    }

    [Fact]
    public async Task CompleteAsync_ShouldGoOn_WhenOnlySomeProgrammesFail()
    {
        // Arrange
        var client = new Mock<IArteClient>();
        client
            .Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string programme, CancellationToken _) => int.Parse(programme[..6], System.Globalization.CultureInfo.InvariantCulture) % 10 == 0 ? null : []);
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>());

        // Act
        var groups = await finder.CompleteAsync(CreateProgrammes(100).Select(ResultGroupDto.FromSingleVersion).ToList(), keepUnanswered: false, CancellationToken.None);

        // Assert
        Assert.Equal(90, groups.Count);
        client.Verify(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(100));
    }

    [Theory]
    [InlineData(23, true, 90, 0)]
    [InlineData(24, true, 90, 2)]
    [InlineData(24 * 8, true, 90, 2)]
    [InlineData(0.9, false, 0, 0)] // announced, but not to be watched yet
    [InlineData(1, false, 0, 2)]
    [InlineData(23, false, 90, 0)] // an old page that is gone
    [InlineData(24, false, 90, 2)]
    public async Task CompleteAsync_ShouldAskAgain_WhenTheAnswerIsOld(double hours, bool isKnown, int daysSinceBroadcast, int expected)
    {
        // Arrange
        var entry = _german with { Timestamp = _clock.Now - TimeSpan.FromDays(daysSinceBroadcast) };
        var answers = _arte.Answers.ToList();
        if (!isKnown)
        {
            _arte.Answers.Clear();
        }

        await CompleteAsync(entry);
        _arte.Requests.Clear();
        _clock.Now += TimeSpan.FromHours(hours);
        answers.ForEach(answer => _arte.Answers[answer.Key] = answer.Value);

        // Act
        var entries = await CompleteAsync(entry);

        // Assert
        Assert.Equal(expected, _arte.Requests.Count);
        Assert.Equal(isKnown || expected > 0 ? 6 : 1, entries.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // arte does not answer at night, so nobody knows whether it is still so
    public async Task CompleteAsync_ShouldAskAgainAtNight_WhenArteDoesNotShowTheProgrammeByDay(bool answersAtNight)
    {
        // Arrange
        var client = new Mock<IArteClient>();
        client.Setup(x => x.GetVersionsAsync("129848-012-A", It.IsAny<CancellationToken>())).ThrowsAsync(new AgeRestrictionException());
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);
        IReadOnlyList<ResultGroupDto> groups = [ResultGroupDto.FromSingleVersion(_german)];

        // Act
        var byDay = (await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None), finder.GetAgeRestriction("129848-012-A") is 16);
        _clock.Now += TimeSpan.FromMinutes(5);
        client.Setup(x => x.GetVersionsAsync("129848-012-A", It.IsAny<CancellationToken>())).ReturnsAsync(answersAtNight ? [] : null);
        var atNight = (await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None), finder.GetAgeRestriction("129848-012-A") is 16);

        // Assert: without an answer it waits for the next run
        Assert.Equal((1, true), (byDay.Item1.Count, byDay.Item2));
        Assert.Equal(answersAtNight ? (1, false) : (0, true), (atNight.Item1.Count, atNight.Item2));
    }

    [Fact]
    public async Task CompleteAsync_ShouldUseTheOldAnswer_WhenArteCannotBeReached()
    {
        // Arrange
        await CompleteAsync(_german);
        _clock.Now += TimeSpan.FromDays(2);
        _arte.Failure = () => throw new HttpRequestException("no route to host");

        // Act
        var entries = await CompleteAsync(_german);

        // Assert
        Assert.Equal(6, entries.Count);
    }

    [Fact]
    public async Task CompleteAsync_ShouldGoOnWithTheNextRun_WhenThereAreManyProgrammes()
    {
        // Arrange
        var entries = CreateProgrammes(ArteVersionFinder.MaxRequestedProgrammes + 10);

        // Act: the second run is a day later, when the answers of the first are old as well
        var first = await CompleteAsync(entries);
        var asked = _arte.Requests.Distinct().Count();
        _clock.Now += TimeSpan.FromDays(1);
        var second = await CompleteAsync(entries);

        // Assert: two pages each
        Assert.Equal((ArteVersionFinder.MaxRequestedProgrammes, 2 * ArteVersionFinder.MaxRequestedProgrammes), (first.Count, asked));
        Assert.Equal((entries.Length, 2 * entries.Length), (second.Count, _arte.Requests.Distinct().Count()));
    }

    [Theory]
    [InlineData("125544-222-A", "28 Minuten", null, "28 minutes", "Une mobilisation (23/12/2026)", "28 Minuten - Une mobilisation (23/12/2026)")]
    [InlineData("125544-222-A", "28 Minuten", "Ein Aufbruch (23.12.2026)", "28 minutes", "Une mobilisation (23/12/2026)", "28 Minuten - Ein Aufbruch (23.12.2026)")]
    [InlineData("125544-222-A", "28 Minuten", null, "28 minutes", null, "28 Minuten")]
    [InlineData("127403-002-A", "Re: Trump treibt US-Forscher nach Europa", null, "ARTE Regards", "La fuite des cerveaux", "Re: Trump treibt US-Forscher nach Europa")]
    [InlineData("123362-000-A", "Weltfestival des Zirkus", null, "Festival mondial du cirque", "Présenté par Calixte", "Weltfestival des Zirkus")] // stands alone, so the title is enough
    public async Task CompleteAsync_ShouldNotGiveAllEpisodesTheSameTitle(string programme, string german, string? germanSubtitle, string french, string? frenchSubtitle, string expected)
    {
        // Arrange
        ArteProgrammeVersion Create(string page, string code, string title, string? subtitle) =>
            new(code, "deu", $"{Stream}{code}/a.m3u8", $"{Stream}{page}/a.m3u8", page, $"https://www.arte.tv/{page}/videos/{programme}/", title, subtitle, null, TimeSpan.Zero);
        IReadOnlyList<ArteProgrammeVersion> versions = [Create("de", "VA", german, germanSubtitle), Create("fr", "VF", french, frenchSubtitle)];
        var client = Mock.Of<IArteClient>(x => x.GetVersionsAsync(programme, It.IsAny<CancellationToken>()) == Task.FromResult<IReadOnlyList<ArteProgrammeVersion>?>(versions));
        var finder = new ArteVersionFinder(client, _cache, Mock.Of<ILogger<ArteVersionFinder>>());

        // Act
        var groups = await finder.CompleteAsync([ResultGroupDto.FromSingleVersion(_german with { WebsiteUrl = $"https://www.arte.tv/fr/videos/{programme}/a/" })], keepUnanswered: false, CancellationToken.None);

        // Assert: arte's page has neither a description nor a duration here
        Assert.Equal(2, groups.Count);
        Assert.All(groups, group => Assert.Equal((expected, "Aus MediathekView", 3044), (group.Versions[0].Title, group.Versions[0].Description, group.Versions[0].Duration.TotalSeconds)));
    }

    [Theory]
    [InlineData(1080, null, "/VA-STA/XQ")] // arte's playlist goes up to 1080p
    [InlineData(null, 720, "/VA-STA/XQ")] // has 720p, too
    [InlineData(null, 480, "/VA-STA/XQ")] // and 432p
    public async Task Subscription_ShouldFindAVideo_ForEveryResolution(int? minHeight, int? maxHeight, string expected)
    {
        // Arrange
        SetSettings(new DownloadSettings { SearchArteLanguages = true, MinHeight = minHeight, MaxHeight = maxHeight }, "deu");
        var burnedIn = _german with { Id = "burned-in", Title = _german.Title + " (mit Untertitel)", VideoUrls = [new VideoUrlDto { Url = "https://arteptweb-a.akamaihd.net/am/129848-012-A_VA-STA_low.mp4", Quality = 1 }] };
        var file = _german with { Id = "file", VideoUrls = [new VideoUrlDto { Url = "https://arteptweb-a.akamaihd.net/am/low.mp4", Quality = 1 }] };

        // Act
        var job = Assert.Single(await GetJobsAsync([burnedIn, file]));

        // Assert
        Assert.Contains(expected, job.DownloadItems.First().SourceUrl, StringComparison.Ordinal);
        Assert.Equal(["burned-in", "file"], job.ReplacedItems.Select(item => item.ItemId).Append(job.ItemId).Distinct().Order());
    }

    [Fact]
    public async Task Subscription_ShouldNotLoadAgain_WhenArteIsNotAskedAnyMore()
    {
        // Arrange: in MediathekView, the original is only listed with other subtitles than arte's best version has
        var jobs = await GetJobsAsync([_german, _polish]);
        var processed = jobs.SelectMany(job => job.ReplacedItems.Select(item => item.ItemId).Append(job.ItemId)).ToHashSet();
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, It.IsIn<string>(processed), It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);
        SetSettings(new DownloadSettings { SearchArteLanguages = false }, string.Empty);

        // Act
        var again = await GetJobsAsync([_german, _polish]);

        // Assert
        Assert.Equal((_polish.Id, _polish.VideoUrls[0].Url), Assert.Single(jobs, job => job.ItemInfo.Language == "nor").ReplacedItems.Single());
        Assert.Empty(again);
    }

    [Fact]
    public async Task Subscription_ShouldRememberTheAddressOfTheEntry_BecauseItsIdCanChange()
    {
        // Arrange: arte's version has the ID of the entry, but another address
        SetSettings(new DownloadSettings { SearchArteLanguages = true }, "deu");
        var file = _german with { VideoUrls = [new VideoUrlDto { Url = "https://arteptweb-a.akamaihd.net/am/129848-012-A_EQ_0_VA-STA_1_AMM.mp4", Quality = 3 }] };

        // Act
        var withFile = Assert.Single(await GetJobsAsync([file]));
        var withPlaylist = Assert.Single(await GetJobsAsync([_german]));

        // Assert
        Assert.Equal(file.Id, withFile.ItemId);
        Assert.Equal([(file.Id, file.VideoUrls[0].Url)], withFile.ReplacedItems);
        Assert.Empty(withPlaylist.ReplacedItems);
    }

    [Fact]
    public async Task Run_ShouldRememberEntries_ThatAreListedAfterTheDownload()
    {
        // Arrange: the German version is there, the original not yet
        var burnedIn = _german with { Id = "later", Title = _german.Title + " (mit Untertitel)", VideoUrls = [new VideoUrlDto { Url = "https://arteptweb-a.akamaihd.net/am/129848-012-A_VA-STA_2_AMM.mp4", Quality = 3 }] };
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, _german.Id, It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        await CreateProcessor([_german, burnedIn, _polish]).ProcessSubscriptionAsync(_subscription, CancellationToken.None);

        // Assert: only once the original is downloaded, its entries are done, too
        _historyMock.Verify(x => x.AddAsync(It.Is<HistoryEpisode>(episode => episode.Describe().Single() == $"Replaced {burnedIn.VideoUrls[0].Url} later - {episode.Title} deu"
            && episode.SubscriptionId == _subscription.Id && episode.GroupKey == "129848-012-A" && episode.GroupKeyOrigin == GroupKeyOrigin.Arte)), Times.Once);
        _historyMock.Verify(x => x.AddAsync(It.IsAny<HistoryEpisode>()), Times.Once);
    }

    [Theory]
    [InlineData("VF-STF", "", ".mkv")]
    [InlineData("VF-STF VO-STE[POL]", "", ".mkv .nor.mka")] // one picture is enough
    [InlineData("VF-STF", "nor,fra", ".mkv")] // the original would be the main video here
    [InlineData("VFAUD", "", ".[AD].fra.mka")] // an audio description only adds its sound
    public async Task Subscription_ShouldTakeThePictureFromAnotherVersion_WhenTheMainOneHasNoFittingResolution(string smallFiles, string languages, string expected)
    {
        // Arrange: MediathekView has a small file only of these versions, and arte's smallest picture is too large
        SetSettings(new DownloadSettings { SearchArteLanguages = true, MaxHeight = 360, SkipVideoQualityProbing = false }, languages);
        _ffmpegMock
            .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string url, CancellationToken _) => new LocalMediaInfo { FilePath = url, Height = url.EndsWith("_low.mp4", StringComparison.Ordinal) ? 240 : 432 });
        _subscription.Accessibility = new AccessibilitySettings { AllowAudioDescription = true };
        var listed = smallFiles.Split(' ').Select(code => CreateEntry("fr", code, "Beforeigners - Saison 2 (6/6)", "beforeigners-saison-2-6-6") with
        {
            VideoUrls = [new VideoUrlDto { Url = $"https://arteptweb-a.akamaihd.net/am/129848-012-A_{code}_low.mp4", Quality = 1 }],
        }).ToList();

        // Act
        var jobs = await GetJobsAsync(listed, downloadSubtitles: false);

        // Assert
        Assert.Equal(expected, string.Concat(jobs.Select(job => Path.GetFileName(Assert.Single(job.DownloadItems).DestinationPath)[Name.Length..]).Order().Select((file, i) => i == 0 ? file : " " + file)));
    }

    [Fact]
    public async Task Subscription_ShouldOnlySaveTheSoundtrackOfOtherBroadcasters_WhenTheVideoHasNoFittingResolution()
    {
        // Arrange: once MediathekView groups its entries
        SetSettings(new DownloadSettings { MinHeight = 1080 }, string.Empty);
        ResultItemDto Create(string title, int quality) => _german with { Id = title, Title = title, WebsiteUrl = "https://www.zdf.de/nieto", VideoUrls = [new VideoUrlDto { Url = $"https://zdf.de/{quality}.mp4", Quality = quality }] };
        var group = new ResultGroupDto { GroupId = "1", Versions = [Create("Nieto", 1), Create("Nieto (Originalversion)", 3)] };

        // Act
        var jobs = await CreateProcessor([group], _client).GetJobsForSubscriptionAsync(_subscription, true, CancellationToken.None);

        // Assert
        Assert.EndsWith(".und.mka", Assert.Single(Assert.Single(jobs).DownloadItems).DestinationPath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Subscription_ShouldNoteTheAddressOnlyOnce()
    {
        // Act
        var jobs = await GetJobsAsync([_german]);

        // Assert: the playlist is there for two resolutions
        Assert.All(jobs, job => Assert.Equal([job.DownloadItems.First().SourceUrl], job.MediaMetadata!.VideoUrls));
    }

    [Fact]
    public async Task Subscription_ShouldLetDownloadsWait_ButShowTheChannel_WhenArteCannotBeReached()
    {
        // Arrange
        _arte.Failure = () => throw new HttpRequestException("no route to host");

        // Act
        var jobs = await GetJobsAsync([_german]);
        var shown = await CreateProcessor([_german]).GetChannelItemsAsync(_subscription, CancellationToken.None).ToListAsync();
        var tested = await CreateProcessor([_german]).TestSubscriptionAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Empty(jobs);
        Assert.Same(_german, Assert.Single(shown).Entry);
        Assert.Equal(_german.Id, Assert.Single(tested).Id);
    }

    [Fact]
    public async Task Subscription_ShouldLetTheVideoWait_WhenTheSubtitlesCannotBeRead()
    {
        // Arrange
        _arte.Broken.Add(_arte.Answers.Single(answer => answer.Value == "beforeigners-page.m3u8").Key);

        // Act
        var files = await GetFilesAsync(_german);

        // Assert: once it is loaded, nothing would look for the subtitles again
        Assert.Equal([".fra.mka", ".nor.mka"], files.Order());
    }

    [Fact]
    public async Task Subscription_ShouldStopAskingForSubtitles_WhenTheyCannotBeRead()
    {
        // Arrange
        SetSettings(new DownloadSettings { SearchArteLanguages = true }, "deu");
        var programmes = CreateProgrammes(10);
        var client = new Mock<IArteClient>();
        client
            .Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string programme, CancellationToken _) =>
                [new ArteProgrammeVersion("VA", "deu", $"{Stream}VA/{programme}.m3u8", $"{Stream}de/{programme}.m3u8", "de", $"https://www.arte.tv/de/videos/{programme}/", $"Karambolage {programme}", null, null, TimeSpan.Zero)]);
        client.Setup(x => x.GetSubtitlesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<SubtitleUrlDto>?)null);

        // Act
        var jobs = await CreateProcessor(programmes, client.Object).GetJobsForSubscriptionAsync(_subscription, true, CancellationToken.None);
        var withoutSubtitles = await CreateProcessor(programmes, client.Object).GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Empty(jobs);
        Assert.Equal(10, withoutSubtitles.Count);
        client.Verify(x => x.GetSubtitlesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(SubscriptionProcessor.MaxSubtitleFailures));

        // Arrange: now only every second one fails
        client
            .Setup(x => x.GetSubtitlesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string url, CancellationToken _) => url.Contains("1-000", StringComparison.Ordinal) || url.Contains("3-000", StringComparison.Ordinal) || url.Contains("5-000", StringComparison.Ordinal) || url.Contains("7-000", StringComparison.Ordinal) ? null : []);

        // Act
        jobs = await CreateProcessor(programmes, client.Object).GetJobsForSubscriptionAsync(_subscription, true, CancellationToken.None);

        // Assert
        Assert.Equal(6, jobs.Count);
    }

    [Fact]
    public async Task Run_ShouldExplainEveryEntry_AlsoThoseArteReplacedOrAdded()
    {
        // Arrange
        var other = _german with { Id = "other", WebsiteUrl = "https://www.zdf.de/serien/tatort-100.html", Title = "Etwas anderes", VideoUrls = [new VideoUrlDto { Url = "https://zdf.de/a.mp4", Quality = 3 }] };
        var run = new SubscriptionRun(_subscription.Id, "Abo");

        // Act
        await CreateProcessor([_german, _polish, other]).ProcessSubscriptionAsync(_subscription, run, CancellationToken.None);

        // Assert
        var log = run.GetLog();
        Assert.Equal([_german.Title, _polish.Title], log.Where(entry => entry.Outcome == RunOutcome.Skipped && entry.Text == RunTexts.GetReplaced("arte")).Select(entry => entry.Title));
        Assert.Contains(log, entry => entry is { Outcome: RunOutcome.New, Title: "Etwas anderes" });
        Assert.True(log.Count > 3);
        Assert.Equal((2, 2), (run.Total, run.Count(RunOutcome.New)));
        Assert.Equal(log.Count - 1, log.Count(entry => entry.Episode == "129848-012-A"));
    }

    [Fact]
    public async Task Run_ShouldTellHowManyProgrammesArteWasAskedAbout()
    {
        // Arrange
        var progress = new List<double>();
        var run = new SubscriptionRun(_subscription.Id, "Abo") { Listener = new Reporter(progress) };

        // Act
        await CreateProcessor(CreateProgrammes(10)).ProcessSubscriptionAsync(_subscription, run, CancellationToken.None);

        // Assert: from 10 to 28 for arte, up to 30 for what comes after it
        var asking = progress.Where(value => value is > 10 and < 28.1).ToList();
        Assert.Equal(10, asking.Count);
        Assert.Equal(progress.Order(), progress);
    }

    private sealed class Reporter(List<double> reported) : IProgress<double>
    {
        public void Report(double value) => reported.Add(value);
    }

    [Fact]
    public async Task Run_ShouldTellWhichProgrammesWait_ForTheirSubtitles()
    {
        // Arrange
        _downloadSubtitles = true;
        _arte.Broken.UnionWith([new Uri(Stream + "de/XQ+KS+CHEV1/129848-012-A.m3u8").AbsolutePath, new Uri(Stream + "fr/XQ+KS+CHEV1/129848-012-A.m3u8").AbsolutePath]);
        var run = new SubscriptionRun(_subscription.Id, "Abo");

        // Act
        await CreateProcessor([_german]).ProcessSubscriptionAsync(_subscription, run, CancellationToken.None);

        // Assert
        Assert.Contains(run.GetLog(), entry => entry is { Outcome: RunOutcome.Waiting, Text: RunTexts.NoSubtitlesFromArte });

        // Assert: the soundtracks have no subtitles, so they do not wait
        Assert.Equal((1, 1), (run.Total, run.Count(RunOutcome.New)));
    }

    [Theory]
    [InlineData(23, 0)]
    [InlineData(24, 50)] // then the entries of MediathekView are better than nothing
    public async Task CompleteAsync_ShouldNotWaitForever_WhenArteNeverAnswers(int hours, int expected)
    {
        // Arrange
        _arte.Failure = () => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent(string.Empty) };
        var entries = CreateProgrammes(50);
        await CompleteAsync(entries);
        _clock.Now += TimeSpan.FromHours(hours);

        // Act
        var completed = await CompleteAsync(entries);
        _arte.Failure = null;
        var afterwards = await CompleteAsync(_german);

        // Assert
        Assert.Equal(expected, completed.Count);
        Assert.Equal(6, afterwards.Count);
    }

    [Theory]
    [InlineData("- 12 -", 0)] // twelve hours are not enough
    [InlineData("- 12 - 12 -", 1)]
    [InlineData("- 12 + 12 - 12 -", 0)] // it answered in between
    [InlineData("- 168 -", 1)] // a run once a week
    [InlineData("- 960 -", 0)] // that long ago, it says nothing about today
    public async Task CompleteAsync_ShouldNotWaitForever_WhenTheServerIsRestartedBeforeEveryRun(string runs, int expected)
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("outage");
        IReadOnlyList<ResultGroupDto> groups = [ResultGroupDto.FromSingleVersion(_german)];
        var client = new Mock<IArteClient>();
        IReadOnlyList<ResultGroupDto> completed = [];

        // Act: hours between runs, "+" if arte answers
        foreach (var step in runs.Split(' '))
        {
            if (int.TryParse(step, out var hours))
            {
                _clock.Now += TimeSpan.FromHours(hours);
                continue;
            }

            client.Setup(x => x.GetVersionsAsync("129848-012-A", It.IsAny<CancellationToken>())).ReturnsAsync(step == "+" ? [] : null);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var outages = new OutageLog(Mock.Of<ILogger<OutageLog>>()) { Folder = folder.FullName };
            completed = await new ArteVersionFinder(client.Object, cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock, outages).CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);
        }

        // Assert
        Assert.Equal(expected, completed.Count);
        folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData("{\"arte\":")]
    [InlineData("null")]
    public void OutageLog_ShouldStartAnew_WhenItsFileIsDamaged(string content)
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("outage");
        File.WriteAllText(Path.Combine(folder.FullName, "outages.json"), content);
        var log = new OutageLog(Mock.Of<ILogger<OutageLog>>()) { Folder = folder.FullName };

        // Act
        var before = log.GetStart("arte");
        log.SetStart("arte", _clock.Now);
        var afterRestart = new OutageLog(Mock.Of<ILogger<OutageLog>>()) { Folder = folder.FullName }.GetStart("arte");

        // Assert
        Assert.Null(before);
        Assert.Equal(_clock.Now, afterRestart);
        folder.Delete(recursive: true);
    }

    [Fact]
    public void RegisterServices_ShouldShareTheOutageLog()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Assert: the finders work without it, but would forget the time
        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, service => service.ServiceType == typeof(IOutageLog)).Lifetime);
    }

    [Fact]
    public async Task CompleteAsync_ShouldWaitAgain_WhenArteAnsweredInBetween()
    {
        // Arrange
        _arte.Failure = () => throw new HttpRequestException("no route to host");
        await CompleteAsync(CreateProgrammes(1));
        _arte.Failure = null;
        await CompleteAsync(_german);
        _clock.Now += TimeSpan.FromDays(1);
        _arte.Failure = () => throw new HttpRequestException("no route to host");

        // Act: a programme that was not asked for before
        var completed = await CompleteAsync(CreateProgrammes(2)[1]);

        // Assert
        Assert.Empty(completed);
    }

    [Fact]
    public async Task CompleteAsync_ShouldAskTheOthers_WhenSomeProgrammesAlwaysFail()
    {
        // Arrange: enough of them to stop every run at once
        var client = new Mock<IArteClient>();
        client
            .Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string programme, CancellationToken token) =>
            {
                var isBroken = int.Parse(programme[..6], System.Globalization.CultureInfo.InvariantCulture) < 8;
                await Task.Delay(isBroken ? 0 : 5, token);
                return isBroken ? null : [];
            });
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>(), _clock);
        var groups = CreateProgrammes(40).Select(ResultGroupDto.FromSingleVersion).ToList();

        // Act
        IReadOnlyList<ResultGroupDto> completed = [];
        for (var i = 0; i < 4; i++)
        {
            completed = await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);
        }

        // Assert
        Assert.Equal(32, completed.Count);
    }

    [Fact]
    public async Task CompleteAsync_ShouldAddWhatAnEpisodeIsAbout_WhenSeveralHaveTheSameTitle()
    {
        // Arrange
        const string Title = "Die besten Reportagen dieser Woche";
        var client = new Mock<IArteClient>();
        client
            .Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string programme, CancellationToken _) =>
            [
                new ArteProgrammeVersion("VA", "deu", $"{Stream}VA/a.m3u8", $"{Stream}de/a.m3u8", "de", "https://www.arte.tv/de/", programme[..6] == "000009" ? Title + " 9" : Title, null, null, TimeSpan.Zero),
                new ArteProgrammeVersion("VF", "fra", $"{Stream}VF/a.m3u8", $"{Stream}fr/a.m3u8", "fr", "https://www.arte.tv/fr/", "Reportages", "Numéro " + programme[..6], null, TimeSpan.Zero),
            ]);
        var finder = new ArteVersionFinder(client.Object, _cache, Mock.Of<ILogger<ArteVersionFinder>>());
        var groups = new[] { 1, 2, 9 }.Select(number => ResultGroupDto.FromSingleVersion(_german with { WebsiteUrl = $"https://www.arte.tv/de/videos/{number:D6}-001-A/a/" })).ToList();

        // Act
        var completed = await finder.CompleteAsync(groups, keepUnanswered: false, CancellationToken.None);

        // Assert
        Assert.Equal([$"{Title} - Numéro 000001", $"{Title} - Numéro 000002", $"{Title} 9"], completed.Select(group => group.Versions[0].Title).Distinct());
    }

    [Fact]
    public async Task CompleteAsync_ShouldTakeTheSubtitlesOfAllStreams_OfTheSameCut()
    {
        // Arrange: older programmes have a stream for every version, and here the French page has another cut
        _arte.Answers["/api/player/v2/config/de/127515-003-A"] = "several-streams-de.json";
        _arte.Change = answer => answer.Contains("\"language\": \"fr\"", StringComparison.Ordinal)
            ? answer.Replace("b4e381c5", "f0000000", StringComparison.Ordinal).Replace("\"seconds\": 3044", "\"seconds\": 3046", StringComparison.Ordinal)
            : answer;

        // Act
        var streams = await CompleteAsync(_german with { WebsiteUrl = "https://www.arte.tv/de/videos/127515-003-A/die-barockerinnen-3-3/" });
        var cuts = await CompleteAsync(_german);

        // Assert
        Assert.All(streams, entry => Assert.Equal(6, entry.SubtitlePlaylists.Distinct().Count()));
        Assert.Equal([Stream + "de/XQ+KS+CHEV1/129848-012-A.m3u8"], cuts[0].SubtitlePlaylists);
        Assert.Equal([Stream.Replace("b4e381c5", "f0000000", StringComparison.Ordinal) + "fr/XQ+KS+CHEV1/129848-012-A.m3u8"], cuts[1].SubtitlePlaylists);
    }

    [Fact]
    public async Task AddSubtitlesAsync_ShouldTakeEachSubtitleOnce()
    {
        // Arrange: both streams have the same ones
        var second = Stream.Replace("b4e381c5", "f0000000", StringComparison.Ordinal) + "de/a.m3u8";
        _arte.Answers[new Uri(second).AbsolutePath] = "beforeigners-page.m3u8";
        var entry = _german with { SubtitlePlaylists = [Stream + "de/XQ+KS+CHEV1/129848-012-A.m3u8", second] };

        // Act
        var completed = await _finder.AddSubtitlesAsync(entry, null, CancellationToken.None);

        // Assert
        Assert.Equal(
            ["deu Forced", "fra Full", "spa Full", "pol Full", "ita Full", "fra Forced"],
            completed!.SubtitleUrls.Select(subtitle => $"{subtitle.Language} {subtitle.Kind}"));
    }

    [Fact]
    public async Task AddSubtitlesAsync_ShouldLeaveEntriesOfMediathekViewAlone()
    {
        // Act
        var completed = await _finder.AddSubtitlesAsync(_german, null, CancellationToken.None);

        // Assert
        Assert.Same(_german, completed);
        Assert.Empty(_arte.Requests);
    }

    private static ResultItemDto[] CreateProgrammes(int count) => Enumerable.Range(0, count)
        .Select(number => CreateEntry("de", "VA", $"Karambolage {number}", "karambolage") with { WebsiteUrl = $"https://www.arte.tv/de/videos/{number:D6}-000-A/karambolage/" })
        .ToArray();

    private static ResultItemDto CreateEntry(string page, string code, string title, string pageName) => new()
    {
        Id = code,
        Channel = $"ARTE.{page.ToUpperInvariant()}",
        Topic = "Fernsehfilme und Serien - Serien",
        Title = title,
        Description = "Aus MediathekView",
        Timestamp = new DateTimeOffset(2026, 9, 21, 9, 49, 7, TimeSpan.Zero),
        Duration = TimeSpan.FromSeconds(3044),
        WebsiteUrl = $"https://www.arte.tv/{page}/videos/129848-012-A/{pageName}/",
        VideoUrls = [new VideoUrlDto { Url = $"{Stream}{Uri.EscapeDataString(code)}/XQ+KS+CHEV1/129848-012-A.m3u8", Quality = 2 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private void SetSettings(DownloadSettings settings, string languages)
    {
        _subscription.Download = settings;
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            settings.SelectedAudioLanguages.Add(language);
        }
    }

    // The files of every job behind the name of the episode, which all of them share
    private async Task<List<string>> GetFilesAsync(ResultItemDto listed, bool downloadSubtitles = true)
    {
        var jobs = await GetJobsAsync([listed], downloadSubtitles);
        var start = Path.Combine("/serien", "Beforeigners", "Staffel 2", Name);
        Assert.All(jobs.SelectMany(job => job.DownloadItems), item => Assert.StartsWith(start, item.DestinationPath, StringComparison.Ordinal));
        return jobs.Select(job => string.Join(' ', job.DownloadItems.Select(item => item.DestinationPath[start.Length..]))).ToList();
    }

    private Task<List<DownloadJob>> GetJobsAsync(IReadOnlyList<ResultItemDto> listed, bool downloadSubtitles = true) =>
        CreateProcessor(listed).GetJobsForSubscriptionAsync(_subscription, downloadSubtitles, CancellationToken.None);

    private SubscriptionProcessor CreateProcessor(IReadOnlyList<ResultItemDto> listed, IArteClient? client = null) =>
        CreateProcessor(listed.Select(ResultGroupDto.FromSingleVersion).ToList(), client ?? _client);

    private SubscriptionProcessor CreateProcessor(IReadOnlyList<ResultGroupDto> groups, IArteClient client)
    {
        var search = new Mock<IMediathekViewApiClient>();
        search
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = 1 }, Groups = groups });
        var configuration = new PluginConfiguration { Paths = { DefaultSubscriptionShowPath = "/serien", DefaultSubscriptionMoviePath = "/filme" }, Download = new() { DownloadSubtitles = _downloadSubtitles } };
        return SubscriptionProcessorFactory.Create(
            search.Object,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            history: _historyMock.Object,
            qualitySelector: new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), _ffmpegMock.Object),
            arteClient: client);
    }

    private async Task<List<ResultItemDto>> CompleteAsync(params ResultItemDto[] entries)
    {
        var groups = await _finder.CompleteAsync(entries.Select(ResultGroupDto.FromSingleVersion).ToList(), keepUnanswered: false, CancellationToken.None);
        return groups.SelectMany(group => group.Versions).ToList();
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
