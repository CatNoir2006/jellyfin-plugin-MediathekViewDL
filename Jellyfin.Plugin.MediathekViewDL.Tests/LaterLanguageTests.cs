using System.Collections.ObjectModel;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Several runs of a subscription, while arte adds one language after the other. What is saved next to the video depends on the
/// video that is there, not on what is listed now.
/// </summary>
public sealed class LaterLanguageTests : IDisposable
{
    private const string Name = "S02E06 - Beforeigners";
    private readonly DirectoryInfo _library = Directory.CreateTempSubdirectory("later-language");
    private readonly Dictionary<string, MediaMetadata> _notes = [];
    private readonly HashSet<string> _history = [];
    private readonly Mock<IEmbeddedMetadataReader> _readerMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private bool _isUnreadable;
    private string? _pending;

    public LaterLanguageTests()
    {
        _readerMock
            .Setup(x => x.TryReadAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? path, CancellationToken _) => _isUnreadable ? new EmbeddedMetadata(null, IsUnreadable: true) : new EmbeddedMetadata(_notes.GetValueOrDefault(Path.GetFileName(path!))));
        _historyMock.Setup(x => x.ContainsAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<IEnumerable<string>>())).ReturnsAsync((Guid _, string? id, IEnumerable<string> _) => _history.Contains(id!));
        _historyMock
            .Setup(x => x.AddAsync(It.IsAny<HistoryEpisode>()))
            .Callback((HistoryEpisode episode) => _history.UnionWith(episode.Versions.Select(version => version.ItemId!)));
    }

    public void Dispose() => _library.Delete(recursive: true);

    [Theory]
    [InlineData("VF 3000|VF 3000, VA 3000|VF 3000, VA 3000, VE[ESP] 3000", ".deu.default.mka .mkv .spa.mka")]
    [InlineData("VF 3000|VF 3000, VA 3100, VE[ESP] 3100, VE[ITA] 3000", ".deu.mkv .ita.mka .mkv .spa.mkv")] // two cuts, and the French one is there
    [InlineData("VF 3000|VF 3000, VA 3000 B, VE[ESP] 3000 B", ".deu.mkv .mkv .spa.mkv")] // another programme with the same title
    [InlineData("VA 3000|VF 3000, VA 3000", ".fra.mka .mkv")]
    [InlineData("VF 3000|VA 3000|VF 3000, VA 3000", ".deu.default.mka .mkv")]
    [InlineData("VE[ESP] 3000|VA 3000 B, VE[ESP] 3000 B", ".deu.mkv .mkv")]
    [InlineData("VF 3000|VF 3000, VFAUD 3000, VA 3000", ".[AD].fra.mka .deu.default.mka .mkv")]
    [InlineData("VF 3000|VF 3000, VA 3100, VAAUD 3100", " [AD].deu.mkv .deu.mkv .mkv")]
    [InlineData("VF 3000|VF 3000, VA 3100, VAAUD 3000", ".[AD].deu.mka .deu.mkv .mkv")]
    public async Task ProcessSubscriptionAsync_ShouldFitEveryLanguageToTheVideo_ThatIsThere(string runs, string expected)
    {
        foreach (var (isEnhanced, hasHistory) in new[] { (false, true), (true, true), (true, false), (false, false) })
        {
            // Arrange
            Reset();

            // Act: every run twice, the second one must not find anything
            foreach (var run in runs.Split('|'))
            {
                await RunAsync(run, isEnhanced, hasHistory);
                Assert.Empty(await RunAsync(run, isEnhanced, hasHistory));
            }

            // Assert
            Assert.Equal(expected, GetFiles());
        }
    }

    [Theory]
    [InlineData("VF 3000", true, ".fra.mkv .mkv")] // the length is unknown, so the whole video is needed
    [InlineData("VF 3000", false, ".fra.mkv .mkv")]
    [InlineData("VF 3000, VA 3000", true, ".fra.mka .mkv")] // but it is most likely the German version that is still listed
    [InlineData("VF 3000, VA 3000", false, ".fra.mka .mkv")]
    public async Task ProcessSubscriptionAsync_ShouldTakeAFileWithoutANoteForGerman(string listed, bool isEnhanced, string expected)
    {
        // Arrange
        AddFile(".mkv", null);

        // Act
        await RunAsync(listed, isEnhanced);

        // Assert
        Assert.Equal(expected, GetFiles());
        Assert.Empty(await RunAsync("VF 3000, VA 3000", isEnhanced));
    }

    [Theory]
    [InlineData(false, false, true, false, FileType.Video, " [DGS].mkv")]
    [InlineData(false, false, false, false, FileType.Strm, ".mkv")]
    [InlineData(false, false, false, true, FileType.Video, ".mkv")]
    [InlineData(true, false, false, false, FileType.Audio, ".mkv", "ard.de")] // others are saved as planned, their sound always fits
    [InlineData(false, true, false, false, FileType.Audio, ".mkv", "ard.de")]
    public async Task PlaceAsync_ShouldNotAdaptVersions_ThatDoNotShareTheVideo(
        bool hasAudioDescription, bool hasClearLanguage, bool hasSignLanguage, bool hasOwnPath, FileType type, string existing, string website = "arte.tv")
    {
        // Arrange: the file is a French one
        AddFile(existing, new MediaMetadata { Id = "1", Language = "fra", DurationSeconds = 2000 });
        var (factory, version, settings) = await CreateManualAsync("VA 3000");
        version = version with
        {
            Entry = version.Entry with { WebsiteUrl = version.Entry.WebsiteUrl!.Replace("arte.tv", website, StringComparison.Ordinal) },
            Plan = version.Plan with { FileType = type, HasAudiodescription = hasAudioDescription, HasClearLanguage = hasClearLanguage, HasSignLanguage = hasSignLanguage },
        };
        settings = settings with { Context = DownloadContext.Subscription, Paths = hasOwnPath ? new CustomPaths(Path.Combine(_library.FullName, "Beforeigners", "Staffel 2"), Name + ".mkv", null) : null };

        // Act
        var placed = await factory.PlaceAsync(version, settings, CancellationToken.None);

        // Assert
        Assert.Same(version, placed);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldLoadSubtitles_ForEveryWholeVideo()
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced: false);

        // Act: next to the German version the Spanish one would only be a soundtrack
        var jobs = await RunAsync("VF 3000, VA 3100, VE[ESP] 3100", isEnhanced: false);

        // Assert
        Assert.Equal([".deu.mkv .deu.fra.vtt", ".spa.mkv .spa.fra.vtt"], jobs.Select(job => string.Join(' ', job.DownloadItems.Select(item => Path.GetFileName(item.DestinationPath)[Name.Length..]))).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessSubscriptionAsync_ShouldWait_WhenTheVideoCannotBeRead(bool isEnhanced)
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced);
        _isUnreadable = true;

        // Act
        var jobs = await RunAsync("VF 3000, VA 3000, VE[ESP] 3000", isEnhanced);

        // Assert
        Assert.Empty(jobs);
        Assert.Equal(["VF"], _history);
        _isUnreadable = false;
        Assert.Equal(2, (await RunAsync("VF 3000, VA 3000, VE[ESP] 3000", isEnhanced)).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessSubscriptionAsync_ShouldWait_WhileTheVideoIsStillLoading(bool isEnhanced)
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced);
        var video = _library.GetFiles("*.mkv", SearchOption.AllDirectories).Single();
        video.Delete();
        _history.Clear();
        _pending = video.FullName;

        // Act: the Spanish sound would fit to the German version, but not to the video
        var jobs = await RunAsync("VF 3000, VA 3100, VE[ESP] 3100", isEnhanced);

        // Assert
        Assert.Empty(jobs);
        Assert.Empty(_history);
        _pending = null;
        AddFile(".mkv", new MediaMetadata { Id = "VF", Language = "fra", DurationSeconds = 3000 });
        await RunAsync("VF 3000, VA 3100, VE[ESP] 3100", isEnhanced);
        Assert.Equal(".deu.mkv .mkv .spa.mkv", GetFiles());
    }

    [Theory]
    [InlineData("VF 3000, VOA 3000")]
    [InlineData("VF 3000|VF 3000, VOA 3000")]
    public async Task ProcessSubscriptionAsync_ShouldNotLetGermanPlayByItself_WhenItIsOnlyWantedAsTheOriginal(string runs)
    {
        // Act
        foreach (var run in runs.Split('|'))
        {
            await RunAsync(run, isEnhanced: false, languages: ["fra", "und"]);
        }

        // Assert: also in a new subscription
        Assert.Empty((await RunAsync(runs.Split('|')[^1], isEnhanced: false, hasHistory: false, languages: ["fra", "und"])));
        Assert.Equal(".deu.mka .mkv", GetFiles());
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldWait_WhenAFileWithAnotherTitleCannotBeRead()
    {
        // Arrange
        var path = Path.Combine(_library.CreateSubdirectory(Path.Combine("Beforeigners", "Staffel 2")).FullName, "S02E06 - Fremdvandrerne.mkv");
        await File.WriteAllTextAsync(path, string.Empty);
        _isUnreadable = true;

        // Act
        var jobs = await RunAsync("VA 3000", isEnhanced: true);

        // Assert
        Assert.Empty(jobs);
        Assert.Empty(_history);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldNotOpenAFile_ThatNamesItsLanguage()
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced: true);
        await RunAsync("VF 3000, VA 3000, VE[ESP] 3000", isEnhanced: true);

        // Act
        await RunAsync("VF 3000, VA 3000, VE[ESP] 3000", isEnhanced: true, hasHistory: false);

        // Assert
        _readerMock.Verify(x => x.TryReadAsync(It.Is<string>(path => path.EndsWith(".mka", StringComparison.Ordinal)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessSubscriptionAsync_ShouldNotAddTheSoundtrack_WhenThereIsAVideoWithIt(bool isEnhanced)
    {
        // Arrange: the second video was loaded by hand
        await RunAsync("VF 3000", isEnhanced);
        AddFile(".deu.mkv", new MediaMetadata { Id = "VA", Language = "deu", DurationSeconds = 3000 });

        // Act
        await RunAsync("VF 3000, VA 3000", isEnhanced);

        // Assert
        Assert.Equal(".deu.mkv .mkv", GetFiles());
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldNotTakeTheAudioDescriptionForTheVideo_ThatIsThere()
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced: false);

        // Act: there is no address for the German version
        await RunAsync("VF 3000, VA 3000 -, VAAUD 3000", isEnhanced: false);

        // Assert
        Assert.Equal(".[AD].deu.mka .mkv", GetFiles());
    }

    [Theory]
    [InlineData("VA 3000", ".deu.mkv")] // whoever picks an entry by hand wants the video
    [InlineData("VF 3000", ".mkv")] // it is already there
    public async Task CreateAsync_ShouldPlanAWholeVideo_ForADownloadByHand(string picked, string expected)
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced: false);
        var (factory, version, settings) = await CreateManualAsync(picked);

        // Act
        var result = await factory.CreateAsync(version, settings, CancellationToken.None);

        // Assert
        Assert.EndsWith(Name + expected, Assert.Single(result.Job!.DownloadItems).DestinationPath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldPassOnTheCancellation_ToTheFilesItReads()
    {
        // Arrange
        await RunAsync("VF 3000", isEnhanced: true);
        using var cancellation = new CancellationTokenSource();
        CancellationToken used = default;
        _readerMock
            .Setup(x => x.TryReadAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((string? _, CancellationToken token) => used = token)
            .ReturnsAsync(default(EmbeddedMetadata));

        // Act
        await RunAsync("VA 3000", isEnhanced: true, cancellationToken: cancellation.Token);

        // Assert
        Assert.Equal(cancellation.Token, used);
    }

    private async Task<(DownloadJobFactory Factory, PlannedVersion Version, JobSettings Settings)> CreateManualAsync(string picked)
    {
        var entry = CreateEntry(picked);
        var configuration = new PluginConfiguration { Paths = { DefaultDownloadPath = _library.FullName } };
        var provider = Mock.Of<IConfigurationProvider>(x => x.Configuration == configuration && x.ConfigurationOrNull == configuration);
        var info = await EnrichmentTestHelper.CreateService(new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService())).DescribeSingleItemAsync(entry, CancellationToken.None);
        info!.Topic = "Beforeigners";
        var fileNames = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), provider, Mock.Of<ILibraryManager>());
        return (new DownloadJobFactory(fileNames, SubscriptionProcessorFactory.CreateQualitySelector(), _readerMock.Object, Mock.Of<IDownloadQueueManager>()), new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(info)), JobSettings.ForManualDownload(configuration, false));
    }

    private void Reset()
    {
        _notes.Clear();
        _history.Clear();
        foreach (var file in _library.GetFiles("*", SearchOption.AllDirectories))
        {
            file.Delete();
        }
    }

    private string GetFiles() => string.Join(' ', _library.GetFiles("*.mk?", SearchOption.AllDirectories).Select(file => file.Name[Name.Length..]).Order(StringComparer.Ordinal));

    private void AddFile(string ending, MediaMetadata? note)
    {
        var path = Path.Combine(_library.CreateSubdirectory(Path.Combine("Beforeigners", "Staffel 2")).FullName, Name + ending);
        File.WriteAllText(path, string.Empty);
        if (note is not null)
        {
            _notes[Path.GetFileName(path)] = note;
        }
    }

    // Finds and saves what is listed, e.g. "VF 3000, VA 3100 B": arte's code, the length, B for another programme, - for no address.
    private async Task<List<DownloadJob>> RunAsync(string listed, bool isEnhanced, bool hasHistory = true, Collection<string>? languages = null, CancellationToken cancellationToken = default)
    {
        var entries = listed.Split(", ").Select(CreateEntry).ToList();
        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = entries.Count }, Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList() });
        var jobs = new List<DownloadJob>();
        var queueMock = new Mock<IDownloadQueueManager>();
        queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback((DownloadJob job, Guid? _) => jobs.Add(job));
        var arteClientMock = new Mock<IArteClient>();
        arteClientMock
            .Setup(x => x.GetSubtitlesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SubtitleUrlDto { Url = "https://example.org/fra.vtt", Type = SubtitleType.WEBVTT, Language = "fra" }]);
        var configuration = new PluginConfiguration { Paths = { DefaultDownloadPath = _library.FullName } };
        queueMock.Setup(x => x.IsPending(It.IsAny<string>())).Returns((string path) => path == _pending);
        var parser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        var processor = SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            parser,
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            new LocalMediaScanner(Mock.Of<ILogger<LocalMediaScanner>>(), parser),
            history: _historyMock.Object,
            queue: queueMock.Object,
            metadataReader: _readerMock.Object,
            arteClient: arteClientMock.Object);

        await processor.ProcessSubscriptionAsync(
            new Subscription { Name = "Beforeigners", IgnoreHistory = !hasHistory, Download = new DownloadSettings { EnhancedDuplicateDetection = isEnhanced, SelectedAudioLanguages = languages ?? [] }, Accessibility = new AccessibilitySettings { AllowAudioDescription = true } },
            cancellationToken);

        jobs.RemoveAll(job => File.Exists(job.DownloadItems.First().DestinationPath) && _history.Add(job.ItemId) | true);
        foreach (var job in jobs)
        {
            AddFile(Path.GetFileName(job.DownloadItems.First().DestinationPath)[Name.Length..], job.MediaMetadata);
            _history.Add(job.ItemId);
        }

        return jobs;
    }

    private static ResultItemDto CreateEntry(string listed)
    {
        var parts = listed.Split(' ');
        var (code, programme) = (parts[0], parts.Contains("B") ? "129848-099-A" : "129848-012-A");
        var page = code is "VA" or "VAAUD" or "VOA" ? "de" : "fr";
        return new ResultItemDto
        {
            Id = programme == "129848-012-A" ? code : code + programme,
            Channel = "ARTE",
            Topic = "Serien",
            Title = "Beforeigners",
            Description = string.Empty,
            Duration = TimeSpan.FromSeconds(int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)),
            WebsiteUrl = $"https://www.arte.tv/{page}/videos/{programme}/beforeigners-{(page == "de" ? "staffel" : "saison")}-2-6-6/",
            VideoUrls = parts.Contains("-") ? [] : [new VideoUrlDto { Url = $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}-ST{(page == "de" ? "A" : "F")}/{programme}.m3u8", Quality = 2 }],
            SubtitleUrls = [],
            SubtitlePlaylists = [$"https://example.org/{code}.m3u8"],
            ExternalIds = [],
        };
    }
}
