using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// The German version of an episode is in the library, the English one is new.
/// </summary>
public class DuplicateFinderTests
{
    private const string LocalFile = "/abo/S02E05 - Zerrissen.mkv";

    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<ILocalMediaScanner> _scannerMock = new();
    private readonly Mock<IDownloadQueueManager> _queueMock = new();
    private readonly Mock<IEmbeddedMetadataReader> _readerMock = new();
    private readonly DuplicateFinder _finder;
    private readonly SubscriptionProcessor _processor;
    private readonly Subscription _subscription = new()
    {
        Id = Guid.NewGuid(),
        Name = "Tatort",
        Download = new DownloadSettings { DownloadPath = "/abo", EnhancedDuplicateDetection = true },
    };

    public DuplicateFinderTests()
    {
        var library = new LocalEpisodeCache();
        library.Add(2, 5, null, LocalFile);
        _scannerMock.Setup(x => x.ScanDirectory("/abo", "Tatort")).Returns(library);

        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());
        var fileNameBuilder = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<MediaBrowser.Controller.Library.ILibraryManager>());
        _finder = new DuplicateFinder(_historyMock.Object, _scannerMock.Object, fileNameBuilder, _readerMock.Object);

        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto
            {
                QueryInfo = new QueryInfoDto { TotalResults = 2 },
                Groups = [ResultGroupDto.FromSingleVersion(CreateEntry("deu", "Zerrissen (S02/E05)")), ResultGroupDto.FromSingleVersion(CreateEntry("eng", "Zerrissen (S02/E05) (Englisch)"))],
            });
        _processor = SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            configurationMock.Object,
            localMediaScanner: _scannerMock.Object,
            history: _historyMock.Object,
            queue: _queueMock.Object);
    }

    [Fact]
    public async Task FindAsync_ShouldTellWhichVersionOfAKnownEpisodeIsMissing()
    {
        // Arrange
        var plan = CreatePlan();

        // Act
        var check = await _finder.FindAsync(plan, _subscription, _finder.ScanLibrary(_subscription), honorHistory: true, CancellationToken.None);

        // Assert
        Assert.Equal(plan.Key, check.Key);
        Assert.Equal("eng", Assert.Single(check.Missing).Entry.Id);
        var existing = Assert.Single(check.Existing);
        Assert.Equal(("deu", ExistenceReason.Library, LocalFile), (existing.Version.Entry.Id, existing.Reason, existing.FilePath));
        Assert.Contains(LocalFile, existing.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindAsync_ShouldLetTheWholeEpisodeWait_WhenItsFileCannotBeRead()
    {
        // Arrange
        _readerMock.Setup(x => x.TryReadAsync(LocalFile, It.IsAny<CancellationToken>())).ReturnsAsync(new EmbeddedMetadata(null, IsUnreadable: true));

        // Act
        var check = await _finder.FindAsync(CreatePlan(), _subscription, _finder.ScanLibrary(_subscription), honorHistory: true, CancellationToken.None);

        // Assert: neither is it missing nor must it get into the history
        Assert.Empty(check.Missing);
        Assert.Equal(["deu", "eng"], check.Existing.Select(existing => existing.Version.Entry.Id).Order());
        Assert.All(check.Existing, existing => Assert.Equal((ExistenceReason.Unreadable, null, false), (existing.Reason, existing.FilePath, existing.IsProcessed)));
        _readerMock.Verify(x => x.TryReadAsync(LocalFile, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FindAsync_ShouldGoOnLooking_WhenOnlyOneOfTheFilesCannotBeRead()
    {
        // Arrange
        const string Unreadable = "/abo/S02E05 - Zerrissen (alt).mkv";
        var library = new LocalEpisodeCache();
        library.Add(2, 5, null, Unreadable);
        library.Add(2, 5, null, LocalFile);
        _readerMock.Setup(x => x.TryReadAsync(Unreadable, It.IsAny<CancellationToken>())).ReturnsAsync(new EmbeddedMetadata(null, IsUnreadable: true));

        // Act
        var check = await _finder.FindAsync(CreatePlan(), _subscription, library, honorHistory: true, CancellationToken.None);

        // Assert: the English version could be in the other one
        Assert.Empty(check.Missing);
        Assert.Equal([("deu", ExistenceReason.Library, LocalFile), ("eng", ExistenceReason.Unreadable, null)], check.Existing.Select(existing => (existing.Version.Entry.Id, existing.Reason, existing.FilePath)));
    }

    [Theory]
    [InlineData(true, false, "eng")]
    [InlineData(false, false, "")] // the channel lists what was downloaded, too
    [InlineData(true, true, "")]
    public async Task FindAsync_ShouldLookIntoTheHistory_IfItCounts(bool honorHistory, bool ignoreHistory, string expectedExisting)
    {
        // Arrange
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, "eng", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);
        _subscription.IgnoreHistory = ignoreHistory;

        // Act
        var check = await _finder.FindAsync(CreatePlan(), _subscription, null, honorHistory, CancellationToken.None);

        // Assert
        Assert.Equal(expectedExisting, string.Join(',', check.Existing.Where(e => e.Reason == ExistenceReason.History && e.FilePath is null).Select(e => e.Version.Entry.Id)));
        Assert.Equal(2, check.Existing.Count + check.Missing.Count);
    }

    [Fact]
    public async Task FindAsync_ShouldNameTheHistoryFirst_WhenTheFileExistsToo()
    {
        // Arrange: known by the address, the ID of an entry can change
        _historyMock
            .Setup(x => x.ContainsAsync(_subscription.Id, It.IsAny<string?>(), It.Is<IEnumerable<string>>(urls => urls.Contains("https://example.org/deu.mp4"))))
            .ReturnsAsync(true);

        // Act
        var check = await _finder.FindAsync(CreatePlan(), _subscription, _finder.ScanLibrary(_subscription), honorHistory: true, CancellationToken.None);

        // Assert
        Assert.Equal(ExistenceReason.History, Assert.Single(check.Existing).Reason);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void ScanLibrary_ShouldOnlyLook_WhenTheSubscriptionWantsIt(bool enhancedDetection, bool ignoreLocalFiles, bool expectedScan)
    {
        // Arrange
        var subscription = _subscription with { IgnoreLocalFiles = ignoreLocalFiles, Download = _subscription.Download with { EnhancedDuplicateDetection = enhancedDetection } };

        // Act
        var library = _finder.ScanLibrary(subscription);

        // Assert
        Assert.Equal(expectedScan, library is not null);
        _scannerMock.Verify(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(expectedScan ? 1 : 0));
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldRememberWhatIsInTheLibrary()
    {
        // Act
        var count = await _processor.ProcessSubscriptionAsync(_subscription, CancellationToken.None);

        // Assert
        Assert.Equal(1, count);
        _queueMock.Verify(x => x.QueueJob(It.Is<DownloadJob>(job => job.ItemId == "eng" && job.Group != null), _subscription.Id), Times.Once);
        _historyMock.Verify(x => x.AddAsync(It.Is<HistoryEpisode>(episode => episode.SubscriptionId == _subscription.Id && episode.Describe().Single() == $"Library - deu {LocalFile} Zerrissen deu")), Times.Once);
        _historyMock.Verify(x => x.AddAsync(It.IsAny<HistoryEpisode>()), Times.Once);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldRememberAFileOnlyOnce_WhenTheHistoryIsIgnored()
    {
        // Arrange: a run before added it
        _subscription.IgnoreHistory = true;
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, "deu", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        await _processor.ProcessSubscriptionAsync(_subscription, CancellationToken.None);

        // Assert
        AssertHistoryIsUnchanged();
    }

    [Fact]
    public async Task OnlyARealRun_ShouldChangeTheHistory()
    {
        // Act: open the virtual channel, look for new items, test the subscription
        var channelItems = await _processor.GetChannelItemsAsync(_subscription, CancellationToken.None).ToListAsync();
        var eligible = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);
        var tested = await _processor.TestSubscriptionAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert: the test does not look into the library
        Assert.Equal((1, 1, 1, 2), (channelItems.Count, eligible.Count, jobs.Count, tested.Count));
        AssertHistoryIsUnchanged();
    }

    private static GroupPlan CreatePlan()
    {
        var versions = new[] { CreateEntry("deu", "Zerrissen (S02/E05)"), CreateEntry("eng", "Zerrissen (S02/E05) (Englisch)") }
            .Select(entry => new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(new VideoInfo { Title = "Zerrissen", SeasonNumber = 2, EpisodeNumber = 5, IsShow = true, Language = entry.Id })))
            .ToList();
        return new GroupPlan(new GroupKey("deu", GroupKeyOrigin.Derived, new VideoRole(VideoKind.Programme, null)), versions, []);
    }

    private static ResultItemDto CreateEntry(string id, string title) => new()
    {
        Id = id,
        Channel = "ARD",
        Topic = "Tatort",
        Title = title,
        Description = string.Empty,
        VideoUrls = [new VideoUrlDto { Url = $"https://example.org/{id}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private void AssertHistoryIsUnchanged() => _historyMock.Verify(
        x => x.AddAsync(It.IsAny<HistoryEpisode>()),
        Times.Never);
}
