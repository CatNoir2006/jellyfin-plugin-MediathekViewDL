using Broadcasters.Api;
using Broadcasters.Api.Ard;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Ard;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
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
/// The page of the ARD names all versions of a programme and what it is.
/// </summary>
public sealed class ArdVersionFinderTests : IDisposable
{
    private const string Sounds = "Die leisen und die großen Töne";
    private const string Princess = "Die Prinzessin aus Glas";
    private const string Page = "Y3JpZDovL2FyZC5kZS90b2VuZQ"; // crid://ard.de/toene
    private const string PageOfDescription = "Y3JpZDovL2FyZC5kZS90b2VuZS9hdWRpb2Rlc2tyaXB0aW9u"; // crid://ard.de/toene/audiodeskription
    private readonly ArdClientTests.FakeArd _ard = new();
    private readonly ArdClient _client;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly VideoParser _parser = new(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
    private readonly ArdVersionFinder _finder;
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Abo", Download = new DownloadSettings { SearchArdVersions = true } };

    public ArdVersionFinderTests()
    {
        _ard.Answers[Page] = "toene.json";
        _client = new ArdClient(new HttpClient(_ard), Mock.Of<ILogger<ArdClient>>());
        _finder = new ArdVersionFinder(_client, _parser, _cache, Mock.Of<ILogger<ArdVersionFinder>>());
    }

    public void Dispose() => _cache.Dispose();

    [Fact]
    public async Task CompleteAsync_ShouldPutAllVersionsIntoOneGroup_AndKeepTheirIds()
    {
        // Act: three entries, one of them with a page of its own, and four versions
        var groups = await CompleteAsync(
            CreateEntry("original", Sounds + " (Originalversion)"),
            CreateEntry("other", "Westpol") with { WebsiteUrl = "https://www.zdf.de/video/westpol" },
            CreateEntry("description", Sounds + " (Audiodeskription)", PageOfDescription),
            CreateEntry("normal", Sounds));

        // Assert
        Assert.Equal(["normal original description ard:" + Page + ":deu-ks", "other"], groups.Select(group => string.Join(' ', group.Versions.OrderBy(version => version.HasClearLanguage).ThenBy(version => version.HasAudiodescription).ThenBy(version => version.IsOriginal).Select(version => version.Id))));
        Assert.All(groups[0].Versions, version => Assert.Equal((Sounds, $"https://www.ardmediathek.de/video/{Page}", TimeSpan.FromSeconds(5718)), (version.Title, version.WebsiteUrl, version.Duration)));
        Assert.Equal(("normal", "deu"), (groups[0].Versions[0].Id, groups[0].Versions[0].Language));
        Assert.Equal(["original"], groups[0].Versions.Single(version => version.IsOriginal == true && version.Language == "fra").Replaces.Select(entry => entry.Id));
        Assert.Single(_ard.Requests);
    }

    [Theory]
    [InlineData("", false, ".mkv; .fra.mka")]
    [InlineData("deu", false, ".mkv")]
    [InlineData("deu,und", false, ".mkv; .fra.mka")] // the original, whatever its language is
    [InlineData("", true, ".mkv; .fra.mka; .[AD].deu.mka; .[KS].deu.mka")]
    public async Task Subscription_ShouldLoadEveryVersionItWants_FromASingleEntry(string languages, bool wantsAll, string expected)
    {
        // Arrange
        languages.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList().ForEach(_subscription.Download.SelectedAudioLanguages.Add);
        _subscription.Accessibility = new() { AllowAudioDescription = wantsAll, AllowClearLanguage = wantsAll };

        // Act: it does not matter which one the search finds
        var normal = await GetFilesAsync(CreateEntry("normal", Sounds));
        var original = await GetFilesAsync(CreateEntry("original", Sounds + " (Originalversion)"));

        // Assert
        Assert.Equal(expected.Split("; ").Order(), normal.Order());
        Assert.Equal(expected.Split("; ").Order(), original.Order());
    }

    [Fact]
    public async Task Subscription_ShouldNotLoadAgain_WhatItLoadedFromMediathekView()
    {
        // Arrange: the original was "und" then
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, It.IsIn("normal", "original"), It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        var files = await GetFilesAsync(CreateEntry("normal", Sounds), CreateEntry("original", Sounds + " (Originalversion)"));

        // Assert
        Assert.Empty(files);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Subscription_ShouldNotAsk_WhenTheOptionIsOff(bool? option)
    {
        // Arrange
        _subscription.Download = new DownloadSettings { SearchArdVersions = option, SearchArteLanguages = true };

        // Act
        var files = await GetFilesAsync(CreateEntry("normal", Sounds));

        // Assert
        Assert.Equal([".mkv"], files);
        Assert.Empty(_ard.Requests);
    }

    [Fact]
    public async Task CompleteAsync_ShouldLeaveAVersionAlone_ThatOnlyItsTitleTells()
    {
        // Arrange: to the player it is the normal sound, and an extra
        _ard.Change = answer => answer.Replace(Sounds, Sounds + " (klare Sprache)", StringComparison.Ordinal).Replace("\"EPISODE\"", "\"EXTRA_BONUS_CONTENT\"", StringComparison.Ordinal);
        var entry = CreateEntry("clear", Sounds + " (klare Sprache)");

        // Act
        var groups = await CompleteAsync(entry);

        // Assert
        Assert.Same(entry, Assert.Single(Assert.Single(groups).Versions));
    }

    [Fact]
    public async Task CompleteAsync_ShouldKeepAVersion_TheArdDoesNotName()
    {
        // Act
        var group = Assert.Single(await CompleteAsync(CreateEntry("normal", Sounds), CreateEntry("signed", Sounds + " (Gebärdensprache)")));

        // Assert: it belongs to the same film, and would be saved elsewhere without its type
        var signed = Assert.Single(group.Versions, version => version.HasSignLanguage == true);
        Assert.Equal(("signed", Sounds, "deu", 5), (signed.Id, signed.Title, signed.Language, group.Versions.Count));
    }

    [Fact]
    public async Task CompleteAsync_ShouldCountAnEntryForOneVersionOnly()
    {
        // Arrange: a second original, which nobody loaded yet
        _ard.Change = answer => answer.Replace("\"kind\": \"speech-optimized\",\n                      \"languageCode\": \"deu\"", "\"kind\": \"standard\",\n                      \"languageCode\": \"eng\"", StringComparison.Ordinal);

        // Act
        var group = Assert.Single(await CompleteAsync(CreateEntry("normal", Sounds), CreateEntry("original", Sounds + " (Originalversion)")));

        // Assert
        var originals = group.Versions.Where(version => version.IsOriginal == true).ToList();
        Assert.Equal(["eng", "fra"], originals.Select(version => version.Language).Order());
        Assert.Equal([0, 1], originals.Select(version => version.Replaces.Count).Order());
        Assert.Equal(2, originals.Select(version => version.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(true, false)] // the address tells it
    [InlineData(false, true)] // the only one there is
    public async Task CompleteAsync_ShouldNotListAVideoTwice_ThatIsNotGerman(bool hasGerman, bool isOtherAddress)
    {
        // Arrange: MediathekView does not say that it is in French
        var french = (await _client.GetProgrammeAsync(Page, CancellationToken.None))!.Versions.Single(version => version.Language == "fra").VideoUrls;
        var client = new Mock<IArdClient>();
        client.Setup(x => x.GetProgrammeAsync(Page, It.IsAny<CancellationToken>())).Returns(async (string page, CancellationToken token) =>
        {
            var answer = (await _client.GetProgrammeAsync(page, token))!;
            return hasGerman ? answer : answer with { Versions = answer.Versions.Where(version => version.Language == "fra").ToList() };
        });
        var finder = new ArdVersionFinder(client.Object, _parser, _cache, Mock.Of<ILogger<ArdVersionFinder>>());
        var entry = CreateEntry("french", Sounds);

        // Act
        var groups = await finder.CompleteAsync([ResultGroupDto.FromSingleVersion(isOtherAddress ? entry : entry with { VideoUrls = french })], false, CancellationToken.None);

        // Assert
        var versions = Assert.Single(groups).Versions;
        Assert.Equal((hasGerman ? 4 : 1, "fra"), (versions.Count, Assert.Single(versions, version => version.Id == "french").Language));
    }

    [Fact]
    public async Task CompleteAsync_ShouldNotTakeGermanSubtitles_ForThoseOfTheOriginal()
    {
        // Arrange: MediathekView does not name their language
        var entry = CreateEntry("normal", Sounds) with { SubtitleUrls = [new SubtitleUrlDto { Url = "https://example.org/a.vtt", Type = SubtitleType.WEBVTT }] };

        // Act
        var group = Assert.Single(await CompleteAsync(entry));

        // Assert
        Assert.All(group.Versions, version => Assert.Equal(("https://example.org/a.vtt", version.IsOriginal == true ? "deu" : null), (Assert.Single(version.SubtitleUrls).Url, version.SubtitleUrls[0].Language)));
    }

    [Theory]
    [InlineData("EPISODE", "Rotkäppchen (1953)", "Rotkäppchen (1962)")]
    [InlineData("EXTRA_MAKING_OF", "Making-of (S01/E05)", "Making-of (S01/E06)")]
    public async Task Subscription_ShouldTellProgrammesApart_WhoseNumberIsNoEpisode(string type, string first, string second)
    {
        // Arrange
        _ard.Change = answer => answer.Replace("\"EPISODE\"", $"\"{type}\"", StringComparison.Ordinal).Replace(Sounds, first, StringComparison.Ordinal);
        await CompleteAsync(CreateEntry("first", first));

        // Act
        var plans = await GetPlansAsync(CreateEntry("first", first));
        _ard.Change = answer => answer.Replace("\"EPISODE\"", $"\"{type}\"", StringComparison.Ordinal).Replace(Sounds, second, StringComparison.Ordinal);
        plans.AddRange(await GetPlansAsync(CreateEntry("second", second)));

        // Assert
        Assert.Equal([first, second], plans.Select(plan => plan.FileTitle).Distinct());
        Assert.All(plans, plan => Assert.Equal((null, null, null), (plan.FileNumber, plan.EpisodeNumber, plan.AbsoluteEpisodeNumber)));
    }

    [Fact]
    public async Task Subscription_ShouldSaveASoundtrack_NextToTheVideoThatIsThere()
    {
        // Arrange: it was an extra until the ARD said that it is a film
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var video = Path.Combine(directory.FullName, Sounds + ".mkv");
            await File.WriteAllTextAsync(video, string.Empty);
            _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, "normal", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);
            var reader = new Mock<IEmbeddedMetadataReader>();
            reader.Setup(x => x.TryReadAsync(video, It.IsAny<CancellationToken>())).ReturnsAsync(new EmbeddedMetadata(new MediaMetadata { Language = "deu", DurationSeconds = 5718 }, false));
            var processor = CreateProcessor([CreateEntry("normal", Sounds)], _client, reader.Object);
            _historyMock.Setup(x => x.GetVideosAsync(_subscription.Id, It.Is<IReadOnlyCollection<string>>(ids => ids.Contains("normal")))).ReturnsAsync([new HistoryFile { Path = video, Version = new HistoryVersion { Language = "deu" } }]);

            // Act
            var jobs = await processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

            // Assert
            Assert.Equal(Path.Combine(directory.FullName, Sounds + ".fra.mka"), Assert.Single(Assert.Single(jobs).DownloadItems).DestinationPath);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task CompleteAsync_ShouldKeepTheEntries_WhenThePageIsGone()
    {
        // Arrange
        _ard.Answers.Clear();
        var entry = CreateEntry("normal", Sounds);

        // Act
        var groups = await CompleteAsync(entry);

        // Assert
        Assert.Same(entry, Assert.Single(Assert.Single(groups).Versions));
    }

    [Theory]
    [InlineData("EXTRA_TRAILER", "Die Prinzessin", "Trailer")]
    [InlineData("EXTRA_MAKING_OF", "Die Prinzessin (1/2)", "Extra")] // not the first part of the film
    [InlineData("EXTRA_BONUS_CONTENT", "Die Prinzessin - Das Interview", "Interview")]
    [InlineData("EPISODE", "Die Prinzessin (5)", "Episode")]
    public async Task Subscription_ShouldKnowWhatItIs_FromTheArd(string type, string title, string expected)
    {
        // Arrange
        _ard.Answers[Page] = "prinzessin-aus-glas.json";
        _ard.Change = answer => answer.Replace("\"EPISODE\"", $"\"{type}\"", StringComparison.Ordinal).Replace(Princess, title, StringComparison.Ordinal);
        _subscription.Series = new() { TreatNonEpisodesAsExtras = true };

        // Act
        var plans = await GetPlansAsync(CreateEntry("normal", title));

        // Assert
        Assert.Equal(expected, Assert.Single(plans).Kind.ToString());
    }

    [Fact]
    public async Task Subscription_ShouldSaveAFilmAsAFilm_EvenAmongExtras()
    {
        // Arrange: "(5)" is no episode, and a film is no extra
        _subscription.Series = new() { TreatNonEpisodesAsExtras = true, SaveGenericExtras = false };
        _ard.Change = answer => answer.Replace(Sounds, "Ostwind (5) - Der große Orkan", StringComparison.Ordinal);

        // Act
        var plans = await GetPlansAsync(CreateEntry("normal", "Ostwind (5) - Der große Orkan"));

        // Assert
        Assert.All(plans, plan => Assert.Equal("Movie", plan.Kind.ToString()));
        Assert.NotEmpty(plans);
    }

    [Theory]
    [InlineData("Folge 10: Changes", "S01E10 Changes")]
    [InlineData("Neues Glück (4) – Zwei Frauen", "S01E04 Neues Glück – Zwei Frauen")]
    [InlineData("Avelano (6/6)", " Avelano (6/6)")] // can also be the parts of one episode
    [InlineData("Folge 4: Aufbruch (S05/E04)", "S05E04 Aufbruch")] // the title knows it better
    [InlineData("Der lange Abschied", " Der lange Abschied")]
    [InlineData("Der Jahresrückblick (2019)", "2019 Der Jahresrückblick")]
    public async Task Subscription_ShouldNumberAnEpisode_OfTheSeason(string title, string expected)
    {
        // Arrange
        _ard.Change = answer => answer.Replace("\"SINGLE\"", "\"SEASON_SERIES\", \"availableSeasons\": [\"1\"]", StringComparison.Ordinal).Replace(Sounds, title, StringComparison.Ordinal);

        // Act
        var plans = await GetPlansAsync(CreateEntry("normal", title));

        // Assert
        Assert.Equal([expected], plans.Select(plan => $"{plan.FileNumber} {plan.Title}").Distinct());
    }

    [Theory]
    [InlineData(true, ".mkv")] // the title does not say that it is French
    [InlineData(false, ".mkv; .fra.mka")]
    public async Task Subscription_ShouldLoadTheWholeOriginal_WhenTheArdHasNoGermanVersion(bool isOnlyFrench, string expected)
    {
        // Arrange
        var client = new Mock<IArdClient>();
        client.Setup(x => x.GetProgrammeAsync(Page, It.IsAny<CancellationToken>())).Returns(async (string page, CancellationToken token) =>
        {
            var answer = (await _client.GetProgrammeAsync(page, token))!;
            return isOnlyFrench ? answer with { Versions = answer.Versions.Where(version => version.Language == "fra").ToList() } : answer;
        });

        // Act
        var jobs = await CreateProcessor([CreateEntry("normal", Sounds)], client.Object).GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(expected, string.Join("; ", jobs.Select(job => Path.GetFileName(job.DownloadItems.First().DestinationPath)[Sounds.Length..])));
    }

    [Theory]
    [InlineData(true, ".und.mka")] // the German version is there, but has to wait
    [InlineData(false, ".mkv")]
    public async Task Subscription_ShouldNotTakeTheOriginalForTheVideo_WhileTheGermanVersionWaits(bool hasGerman, string expected)
    {
        // Arrange: two pages, and the ARD only answers for that of the original
        var client = new Mock<IArdClient>();
        client.Setup(x => x.GetProgrammeAsync("b3JpZ2luYWw", It.IsAny<CancellationToken>())).ReturnsAsync(BroadcasterProgramme.NotFound);
        var original = CreateEntry("original", "Die Stille (Originalversion)", "b3JpZ2luYWw");

        // Act
        var jobs = await CreateProcessor(hasGerman ? [CreateEntry("silent", "Die Stille", "c2lsZW50"), original] : [original], client.Object).GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal("Die Stille" + expected, Path.GetFileName(Assert.Single(jobs).DownloadItems.First().DestinationPath));
    }

    [Fact]
    public async Task Run_ShouldExplainEveryEntry_AndWhatWaits()
    {
        // Arrange
        var client = new Mock<IArdClient>();
        client.Setup(x => x.GetProgrammeAsync(Page, It.IsAny<CancellationToken>())).Returns((string page, CancellationToken token) => _client.GetProgrammeAsync(page, token));
        client.Setup(x => x.GetProgrammeAsync("bmlnaHQvMQ", It.IsAny<CancellationToken>())).ThrowsAsync(new AgeRestrictionException());
        client.Setup(x => x.GetProgrammeAsync("c2lsZW50", It.IsAny<CancellationToken>())).ReturnsAsync((BroadcasterProgramme?)null);
        var run = new SubscriptionRun(_subscription.Id, _subscription.Name);

        // Act
        await CreateProcessor([CreateEntry("normal", Sounds), CreateEntry("night", "Die Nacht", "bmlnaHQvMQ"), CreateEntry("night-original", "Die Nacht (Originalversion)", "bmlnaHQvMQ"), CreateEntry("silent", "Die Stille", "c2lsZW50")], client.Object)
            .ProcessSubscriptionAsync(_subscription, run, CancellationToken.None);

        // Assert
        Assert.Equal(
            new[]
            {
                "Skipped: Fassung mit Audiodeskription, im Abo ausgeschaltet",
                "Skipped: Fassung mit klarer Sprache, im Abo ausgeschaltet",
                $"New: {Sounds}.mkv",
                $"New: {Sounds}.fra.mka",
                "Waiting: Erst ab 16: die ARD gibt die Sendung nur von 22 bis 6 Uhr frei, ein Lauf in dieser Zeit lädt sie",
                "Waiting: Erst ab 16: die ARD gibt die Sendung nur von 22 bis 6 Uhr frei, ein Lauf in dieser Zeit lädt sie",
                "Waiting: Die ARD hat noch nicht geantwortet, der nächste Lauf versucht es wieder",
            }.Order(),
            run.GetLog().Select(entry => $"{entry.Outcome}: {entry.Text}").Order());

        // Both versions are one programme.
        Assert.StartsWith("Eine Sendung ab 16 übersprungen, die ARD gibt sie nur von 22 bis 6 Uhr frei.", run.ErrorMessage, StringComparison.Ordinal);
    }

    private static ResultItemDto CreateEntry(string id, string title, string page = Page) => new()
    {
        Id = id,
        Channel = "ARD",
        Topic = "Filme in der ARD",
        Title = title,
        Description = "Aus MediathekView",
        Timestamp = new DateTimeOffset(2026, 12, 20, 19, 15, 0, TimeSpan.Zero),
        Duration = TimeSpan.FromSeconds(5718),
        WebsiteUrl = $"https://www.ardmediathek.de/video/{page}",
        VideoUrls = [new VideoUrlDto { Url = $"https://example.org/{id}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private Task<IReadOnlyList<ResultGroupDto>> CompleteAsync(params ResultItemDto[] entries) =>
        _finder.CompleteAsync(entries.Select(ResultGroupDto.FromSingleVersion).ToList(), keepUnanswered: false, CancellationToken.None);

    // The files behind the name of the film, which all of them share
    private async Task<List<string>> GetFilesAsync(params ResultItemDto[] entries)
    {
        var jobs = await CreateProcessor(entries, _client).GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);
        return jobs.SelectMany(job => job.DownloadItems).Select(item => Path.GetFileName(item.DestinationPath)[Sounds.Length..]).ToList();
    }

    private async Task<List<Services.Planning.DownloadPlan>> GetPlansAsync(params ResultItemDto[] entries) =>
        await CreateProcessor(entries, _client).GetEligibleItemsAsync(_subscription, CancellationToken.None).Select(version => version.Plan).ToListAsync();

    private SubscriptionProcessor CreateProcessor(ResultItemDto[] entries, IArdClient client, IEmbeddedMetadataReader? metadataReader = null)
    {
        var search = new Mock<IMediathekViewApiClient>();
        search
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = 1 }, Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList() });
        var configuration = new PluginConfiguration { Paths = { DefaultSubscriptionShowPath = "/serien", DefaultSubscriptionMoviePath = "/filme" } };
        return SubscriptionProcessorFactory.Create(
            search.Object,
            _parser,
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            history: _historyMock.Object,
            metadataReader: metadataReader,
            ardClient: client);
    }
}
