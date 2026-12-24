using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Entries of arte with the playlist of the German page. The address does not name a language, and the title does not either.
/// </summary>
public class ArtePlaylistTests
{
    private const string Playlist = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/dc9f187b-c4d7-4cc2-a799-1ac9491962cd/de/XQ+KS+CHEV1/129848-012-A.m3u8";
    private readonly Mock<IArteClient> _arteMock = new();
    private readonly Mock<TimeProvider> _clockMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly ArtePlaylistEnricher _enricher;
    private DateTimeOffset _now = new(2026, 12, 25, 6, 0, 0, TimeSpan.Zero);

    public ArtePlaylistTests()
    {
        _clockMock.Setup(x => x.GetUtcNow()).Returns(() => _now);
        _enricher = new ArtePlaylistEnricher(_arteMock.Object, new MemoryCache(new MemoryCacheOptions()), _clockMock.Object);
    }

    [Theory]
    [InlineData("", "page Video:fra")] // no German version: that is the French one
    [InlineData("deu", "")] // not wanted
    [InlineData("deu,und", "page Video:fra")] // but as the original
    [InlineData("fra", "page Video:fra")]
    public async Task GetEligibleItemsAsync_ShouldNotTakeTheFrenchVersionForGerman(string languages, string expected)
    {
        // Arrange
        SetSoundtrack(Playlist, new ArteSoundtrack("fra", true, false));

        // Act & Assert
        Assert.Equal(expected, await GetVersionsAsync(languages, CreateEntry("page", Playlist)));
    }

    [Theory]
    [InlineData("fra", "Audio:fra Video:deu")] // the German version came later
    [InlineData("deu", "Audio:fra Video:deu")]
    [InlineData("gone", "Audio:fra Video:deu")] // and cannot be downloaded
    public async Task GetEligibleItemsAsync_ShouldTakeEverySoundtrackOnce(string language, string expected)
    {
        // Arrange
        SetSoundtrack(Playlist, language == "gone" ? null : new ArteSoundtrack(language, language == "fra", false));

        // Act
        var (jobs, _) = await RunAsync(CreateEntry("page", Playlist), CreateEntry("VOF", WithCode("VOF-STA")), CreateEntry("VA", WithCode("VA")));

        // Assert
        Assert.Equal(expected, jobs);
    }

    [Theory]
    [InlineData("eng", "Video:eng")]
    [InlineData("deu", "Video:deu")]
    [InlineData("und", "Video:und")] // arte does not know either
    public async Task Run_ShouldLoadTheOriginalOnce_WhenOnlyThePlaylistNamesItsLanguage(string language, string expected)
    {
        // Arrange: the addresses of the others only say "VO"
        SetSoundtrack(Playlist, new ArteSoundtrack(language, true, false));

        // Act
        var (jobs, _) = await RunAsync(CreateEntry("page", Playlist), CreateEntry("german", WithCode("VO-STA")), CreateEntry("french", WithCode("VO-STF")));

        // Assert
        Assert.Equal(expected, jobs);
    }

    [Fact]
    public async Task Run_ShouldKeepOtherLanguages_NextToTheOriginal()
    {
        // Arrange: a dubbed version says nothing about the original
        SetSoundtrack(Playlist, new ArteSoundtrack("fra", false, false));

        // Act
        var (jobs, _) = await RunAsync(CreateEntry("page", Playlist), CreateEntry("original", WithCode("VO-STA")));

        // Assert
        Assert.Equal("Audio:fra Video:und", jobs);
    }

    [Fact]
    public async Task Run_ShouldNotTakeAFrenchOriginal_ForTheOneInAnotherLanguage()
    {
        // Act: a programme in two languages. Only what arte names itself is certain, and here it is asked for nothing
        var (jobs, _) = await RunAsync(CreateEntry("french", WithCode("VOF-STA")), CreateEntry("other", WithCode("VO-STA")));

        // Assert
        Assert.Equal("fra und", string.Join(' ', jobs.Split(' ').Select(job => job.Split(':')[1]).Order(StringComparer.Ordinal)));
        _arteMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("deu", true)] // it can be German
    [InlineData("deu", false)] // gone
    public async Task GetChannelItemsAsync_ShouldShowTheEntry_WhenArteDoesNotAnswer(string languages, bool isShown)
    {
        // Arrange
        if (!isShown)
        {
            SetSoundtrack(Playlist, null);
        }

        // Act: whoever opens the channel wants to watch now
        var subscription = new Subscription { Name = "Kino", Download = new DownloadSettings { SelectedAudioLanguages = [.. languages.Split(',', StringSplitOptions.RemoveEmptyEntries)] } };
        var processor = CreateProcessor([CreateEntry("page", Playlist)], Mock.Of<IDownloadQueueManager>());
        var inChannel = await processor.GetChannelItemsAsync(subscription, CancellationToken.None).ToListAsync();
        var inTest = await processor.TestSubscriptionAsync(subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal((isShown ? 1 : 0, isShown ? 1 : 0), (inChannel.Count, inTest.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_ShouldNotComplain_AboutWhatWasDownloadedBefore(bool isGone)
    {
        // Arrange
        if (isGone)
        {
            SetSoundtrack(Playlist, null);
        }

        _historyMock.Setup(x => x.ContainsAsync(It.IsAny<Guid>(), "page", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        var (jobs, run) = await RunAsync(CreateEntry("page", Playlist));

        // Assert
        Assert.Empty(jobs);
        Assert.Equal(RunOutcome.Existing, Assert.Single(run.GetLog()).Outcome);
    }

    [Fact]
    public async Task Run_ShouldLetTheProgrammeWait_WhenArteDoesNotAnswer()
    {
        // Arrange: a guess would stay in the history for good
        _arteMock.Setup(x => x.GetFirstSoundtrackAsync(Playlist, It.IsAny<CancellationToken>())).ReturnsAsync((ArteSoundtrackAnswer?)null);
        var other = CreateEntry("other", WithCode("VA").Replace("129848-012-A", "129848-011-A", StringComparison.Ordinal)) with { Title = "Andere", WebsiteUrl = "https://www.arte.tv/de/videos/129848-011-A/andere/" };

        // Act
        var (jobs, run) = await RunAsync(CreateEntry("page", Playlist), CreateEntry("VOF", WithCode("VOF-STA")), other);

        // Assert
        Assert.Equal("Video:deu", jobs);
        Assert.Equal(["Waiting Eureka", "Waiting Eureka", "New Andere"], run.GetLog().Select(entry => $"{entry.Outcome} {entry.Title}"));
    }

    [Fact]
    public async Task Run_ShouldTell_WhenTheVideoIsGone()
    {
        // Arrange
        SetSoundtrack(Playlist, null);

        // Act
        var (jobs, run) = await RunAsync(CreateEntry("page", Playlist));

        // Assert
        Assert.Empty(jobs);
        Assert.Equal((RunOutcome.Failed, "Das Video ist bei arte nicht mehr erreichbar"), (Assert.Single(run.GetLog()).Outcome, run.GetLog()[0].Text));
    }

    [Theory]
    [InlineData("https://manifest-arte.akamaized.net/api/manifest/v1/Generate/dc9f187b/VOF-STA/XQ/129848-012-A.m3u8", "https://www.arte.tv/de/videos/129848-012-A/eureka/", null)] // it names the language
    [InlineData("https://arteptweb-a.akamaihd.net/am/ptweb/129848-012-A.mp4", "https://www.arte.tv/de/videos/129848-012-A/eureka/", null)]
    [InlineData(Playlist, "https://www.zdf.de/filme/eureka-100.html", null)]
    [InlineData(Playlist, null, null)]
    [InlineData(Playlist, "https://www.arte.tv/de/videos/129848-012-A/eureka/", "nor")] // arte named it already
    public async Task EnrichAsync_ShouldOnlyAsk_WhenTheAddressDoesNotNameTheLanguage(string video, string? page, string? language)
    {
        // Act
        var facts = await EnrichAsync(CreateEntry("1", video) with { WebsiteUrl = page!, Language = language });

        // Assert
        Assert.Null(facts);
        _arteMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnrichAsync_ShouldTellEverythingArteNames()
    {
        // Arrange
        SetSoundtrack(Playlist, new ArteSoundtrack("deu", false, true));

        // Act
        var version = (await EnrichAsync(CreateEntry("1", Playlist)))!.Version;

        // Assert
        Assert.Equal(("deu", false, true), (version.Language!.Value, version.IsOriginal!.Value, version.HasAudiodescription!.Value));
        Assert.Equal(FactSource.ExternalApi, version.Language.Source);
    }

    [Fact]
    public async Task EnrichAsync_ShouldRememberTheAnswer()
    {
        // Arrange
        SetSoundtrack(Playlist, new ArteSoundtrack("fra", true, false));

        // Act
        await EnrichAsync(CreateEntry("1", Playlist));
        var facts = await EnrichAsync(CreateEntry("1", Playlist));

        // Assert
        Assert.Equal("fra", facts!.Version.Language!.Value);
        _arteMock.Verify(x => x.GetFirstSoundtrackAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_ShouldStopAsking_WhenArteDoesNotAnswer()
    {
        // Arrange: two failures in a row are nothing yet
        SetSoundtrack(Playlist, new ArteSoundtrack("fra", true, false));
        await AskAsync(0, 1);
        await EnrichAsync(CreateEntry("1", Playlist));

        // Act: each one could take as long as the timeout
        var states = await AskAsync(Enumerable.Range(10, 10).ToArray());

        // Assert: what is known already does not need arte
        Assert.All(states, state => Assert.Equal(("und", true), state));
        VerifyRequests(2 + 1 + ArtePlaylistEnricher.MaxFailures);
        Assert.Equal("fra", (await EnrichAsync(CreateEntry("1", Playlist)))!.Version.Language!.Value);

        // After a while it is asked again
        _now += TimeSpan.FromMinutes(11);
        await AskAsync(19);
        VerifyRequests(2 + 1 + ArtePlaylistEnricher.MaxFailures + 1);
    }

    [Fact]
    public async Task EnrichAsync_ShouldGetToTheOthers_WhenTheFirstPlaylistsAlwaysFail()
    {
        // Arrange
        SetSoundtrack(Playlist, new ArteSoundtrack("deu", false, false));
        await AskAsync(0, 1, 2);
        var paused = (await EnrichAsync(CreateEntry("1", Playlist)))!.Version.CanBeAskedAgain!.Value;

        // Act: the next run, in the same order
        _now += TimeSpan.FromHours(6);
        await AskAsync(0, 1, 2);
        var facts = await EnrichAsync(CreateEntry("1", Playlist));

        // Assert
        Assert.True(paused);
        Assert.Equal(("deu", null), (facts!.Version.Language!.Value, facts.Version.CanBeAskedAgain));
    }

    [Fact]
    public async Task EnrichAsync_ShouldNotAskTwiceInARow_ForWhatFailed()
    {
        // Act: two subscriptions with the same entry
        await AskAsync(0, 0);

        // Assert
        VerifyRequests(1);
    }

    [Fact]
    public async Task EnrichAsync_ShouldNotAskForEver_WhenManyFailAgain()
    {
        // Arrange: more fail with every run
        for (var run = 0; run < 5; run++)
        {
            await AskAsync(Enumerable.Range(run * 3, 3).ToArray());
            _now += TimeSpan.FromHours(1);
        }

        _arteMock.Invocations.Clear();

        // Act
        await AskAsync(Enumerable.Range(0, 15).ToArray());

        // Assert
        VerifyRequests(ArtePlaylistEnricher.MaxRepeatedFailures);
    }

    [Fact]
    public async Task EnrichAsync_ShouldGetToTheOthers_WhenManyPlaylistsAlwaysFail()
    {
        // Arrange: more than arte is asked for in a row
        SetSoundtrack(Playlist, new ArteSoundtrack("deu", false, false));
        var dead = Enumerable.Range(0, ArtePlaylistEnricher.MaxRepeatedFailures + 2).ToArray();

        // Act: every 6 hours, always in the same order
        for (var run = 0; run < 12; run++)
        {
            await AskAsync(dead);
            if ((await EnrichAsync(CreateEntry("1", Playlist)))!.Version.Language!.Value == "deu")
            {
                return;
            }

            _now += TimeSpan.FromHours(6);
        }

        // Assert
        Assert.Fail("It never had its turn.");
    }

    [Fact]
    public async Task EnrichAsync_ShouldGiveUp_AfterADay()
    {
        // Act
        var states = new List<bool>();
        foreach (var hours in new[] { 0, 6, 17, 1 })
        {
            _now += TimeSpan.FromHours(hours);
            states.Add((await AskAsync(0))[0].CanBeAskedAgain!.Value);
        }

        // Assert
        Assert.Equal([true, true, true, false], states);

        // From then on, once a day is enough
        _arteMock.Invocations.Clear();
        await AskAsync(0);
        _now += TimeSpan.FromHours(6);
        await AskAsync(0);
        VerifyRequests(0);
        _now += TimeSpan.FromHours(18);
        await AskAsync(0);
        VerifyRequests(1);
    }

    [Fact]
    public async Task EnrichAsync_ShouldNotBotherArte_WhenThePlaylistIsGone()
    {
        // Arrange
        SetSoundtrack(Playlist, null);

        // Act
        var first = await EnrichAsync(CreateEntry("1", Playlist));
        await EnrichAsync(CreateEntry("1", Playlist));

        // Assert
        Assert.Equal(("und", false), (first!.Version.Language!.Value, first.Version.CanBeAskedAgain!.Value));
        VerifyRequests(1);
    }

    private static string WithCode(string code) => Playlist.Replace("/de/", $"/{code}/", StringComparison.Ordinal);

    // Asks for playlists that do not answer, as long as nothing else is set up.
    private async Task<List<(string Language, bool? CanBeAskedAgain)>> AskAsync(params int[] numbers)
    {
        var states = new List<(string, bool?)>();
        foreach (var number in numbers)
        {
            var facts = (await EnrichAsync(CreateEntry("1", Playlist + number)))!.Version;
            states.Add((facts.Language!.Value, facts.CanBeAskedAgain?.Value));
        }

        return states;
    }

    private void VerifyRequests(int count) => _arteMock.Verify(x => x.GetFirstSoundtrackAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(count));

    private static ResultItemDto CreateEntry(string id, string video) => new()
    {
        Id = id,
        Channel = "ARTE.DE",
        Topic = "Kino - Filme",
        Title = "Eureka",
        Description = string.Empty,
        Duration = TimeSpan.FromMinutes(90),
        WebsiteUrl = "https://www.arte.tv/de/videos/129848-012-A/eureka/",
        VideoUrls = [new VideoUrlDto { Url = video, Quality = 2 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private void SetSoundtrack(string playlist, ArteSoundtrack? soundtrack) =>
        _arteMock.Setup(x => x.GetFirstSoundtrackAsync(playlist, It.IsAny<CancellationToken>())).ReturnsAsync(new ArteSoundtrackAnswer(soundtrack));

    private Task<EntryFacts?> EnrichAsync(ResultItemDto entry) =>
        _enricher.EnrichAsync(new EnrichmentContext(ResultGroupDto.FromSingleVersion(entry), entry, null, EntryFacts.Empty), CancellationToken.None);

    private async Task<string> GetVersionsAsync(string languages, params ResultItemDto[] entries)
    {
        var subscription = new Subscription { Name = "Kino", Download = new DownloadSettings { SelectedAudioLanguages = [.. languages.Split(',', StringSplitOptions.RemoveEmptyEntries)] } };
        var versions = await CreateProcessor(entries, Mock.Of<IDownloadQueueManager>()).GetEligibleItemsAsync(subscription, CancellationToken.None).ToListAsync();
        return string.Join(", ", versions.Select(version => $"{version.Entry.Id} {version.Plan.FileType}:{version.Plan.Language}").Order(StringComparer.Ordinal));
    }

    private async Task<(string Jobs, SubscriptionRun Run)> RunAsync(params ResultItemDto[] entries)
    {
        var jobs = new List<DownloadJob>();
        var queueMock = new Mock<IDownloadQueueManager>();
        queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback((DownloadJob job, Guid? _) => jobs.Add(job));
        var run = new SubscriptionRun(Guid.NewGuid(), "Kino");
        await CreateProcessor(entries, queueMock.Object).ProcessSubscriptionAsync(new Subscription { Name = "Kino" }, run, CancellationToken.None);
        return (string.Join(' ', jobs.Select(job => $"{(job.DownloadItems.First().JobType == DownloadType.FFmpegDownload ? "Video" : "Audio")}:{job.ItemInfo.Language}").Order(StringComparer.Ordinal)), run);
    }

    private SubscriptionProcessor CreateProcessor(ResultItemDto[] entries, IDownloadQueueManager queue)
    {
        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = entries.Length }, Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList() });
        var configuration = new PluginConfiguration { Paths = { DefaultDownloadPath = "/abo" } };
        return SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            history: _historyMock.Object,
            queue: queue,
            arteClient: _arteMock.Object);
    }
}
