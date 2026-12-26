using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Finishing;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadFinisherTests
{
    private static readonly Guid _subscriptionId = Guid.NewGuid();

    private readonly PluginConfiguration _configuration = new() { Download = { ScanLibraryAfterDownload = true } };
    private readonly Mock<INfoService> _nfoMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<ILibraryManager> _libraryMock = new();
    private readonly List<string> _steps = [];
    private readonly DownloadFinisher _finisher;

    public DownloadFinisherTests()
    {
        _nfoMock.Setup(x => x.CreateNfo(It.IsAny<NfoDTO>())).Callback(() => _steps.Add("nfo")).Returns(true);
        _historyMock
            .Setup(x => x.AddAsync(It.IsAny<HistoryEpisode>()))
            .Callback((HistoryEpisode episode) => _steps.Add($"history {(episode.SubscriptionId == _subscriptionId ? "subscription" : episode.SubscriptionId ?? (object)"by hand")}: {string.Join(", ", episode.Describe())}"))
            .Returns(Task.CompletedTask);
        _libraryMock.Setup(x => x.QueueLibraryScan()).Callback(() => _steps.Add("scan"));

        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);
        _finisher = new DownloadFinisher(_nfoMock.Object, _historyMock.Object, _libraryMock.Object, configurationMock.Object, Mock.Of<ILogger<DownloadFinisher>>());
    }

    [Fact]
    public async Task FinishAsync_ShouldKeepTheOrder()
    {
        // Act
        var finished = await _finisher.FinishAsync(CreateJob(), CreateResult("new", "new"), _subscriptionId);
        _finisher.ScanLibrary();

        // Assert
        Assert.Equal(new FinishResult(true), finished);
        Assert.Equal(
            [
                "nfo",
                "history subscription: Downloaded https://ard.de/film.mp4 id /missing/Film.mkv Film eng, Downloaded https://ard.de/film.vtt id /missing/Film.vtt Film eng",
                "scan"
            ],
            _steps);
    }

    [Fact]
    public async Task FinishAsync_ShouldRememberTheReplacedItems_WithoutAFile()
    {
        // Arrange
        var job = CreateJob(("other", "https://arte.tv/other.mp4"));

        // Act
        await _finisher.FinishAsync(job, CreateResult("new", "new"), _subscriptionId);

        // Assert
        Assert.Equal(["nfo", "history"], _steps.Select(step => step.Split(' ')[0]));
        Assert.EndsWith(", Replaced https://arte.tv/other.mp4 other - Film eng", _steps[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new", "failed", false, "nfo, scan")]
    [InlineData("there", "failed", false, "nfo, scan")] // the NFO file is new
    [InlineData("there", "new", true, "nfo, history, scan")]
    [InlineData("failed", "new", false, "scan")] // no NFO file without its main file
    [InlineData("failed", "there", false, "")]
    [InlineData("failed", "failed", false, "")]
    [InlineData("new", null, false, "nfo, scan")] // cancelled in between
    [InlineData(null, null, false, "")] // cancelled at once
    public async Task FinishAsync_ShouldOnlyDoWhatTheFilesNeed(string? video, string? subtitle, bool isComplete, string expectedSteps)
    {
        // Act
        var finished = await _finisher.FinishAsync(CreateJob(), CreateResult(video, subtitle), _subscriptionId);
        _finisher.ScanLibrary();

        // Assert
        Assert.Equal(new FinishResult(isComplete), finished);
        Assert.Equal(expectedSteps, string.Join(", ", _steps.Select(step => step.Split(' ')[0])));
    }

    [Fact]
    public async Task FinishAsync_ShouldNotRememberASubtitle_ThatTheBroadcasterDoesNotHave()
    {
        // Arrange
        var failed = CreateResult("new", "failed");
        var result = new DownloadJobResult { Success = true, ItemResults = failed.ItemResults };

        // Act
        var finished = await _finisher.FinishAsync(CreateJob(), result, _subscriptionId);

        // Assert
        Assert.Equal(new FinishResult(true), finished);
        Assert.Equal(["nfo", "history subscription: Downloaded https://ard.de/film.mp4 id /missing/Film.mkv Film eng"], _steps);
    }

    [Fact]
    public async Task FinishAsync_ShouldLeaveTheHistoryAlone_WhenTheNfoCannotBeWritten()
    {
        // Arrange
        _nfoMock.Setup(x => x.CreateNfo(It.IsAny<NfoDTO>())).Returns(false);

        // Act
        var finished = await _finisher.FinishAsync(CreateJob(), CreateResult("new", "new"), _subscriptionId);
        _finisher.ScanLibrary();

        // Assert: the next run tries again, but the video is scanned already
        Assert.Equal(new FinishResult(false, "Die NFO-Datei konnte nicht geschrieben werden."), finished);
        Assert.Equal(["scan"], _steps);
    }

    [Fact]
    public async Task FinishAsync_ShouldNotNeedAnNfo_WhenTheSubscriptionWantsNone()
    {
        // Arrange
        var job = CreateJob();
        job.NfoMetadata = null;

        // Act
        var finished = await _finisher.FinishAsync(job, CreateResult("there", "there"), subscriptionId: null);
        _finisher.ScanLibrary();

        // Assert: a manual download has no subscription, and there is nothing new
        Assert.True(finished.IsComplete);
        Assert.StartsWith("history by hand: ", Assert.Single(_steps), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanLibrary_ShouldStillScan_WhenTheHistoryFails()
    {
        // Arrange
        _historyMock
            .Setup(x => x.AddAsync(It.IsAny<HistoryEpisode>()))
            .ThrowsAsync(new InvalidOperationException("database is locked"));

        // Act
        var act = () => _finisher.FinishAsync(CreateJob(), CreateResult("new", "new"), _subscriptionId);

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(act);
        _finisher.ScanLibrary();
        Assert.Equal(["nfo", "scan"], _steps);
    }

    [Fact]
    public async Task ScanLibrary_ShouldScanOnce_ForAllFilesSinceTheLastScan()
    {
        // Arrange: switched off for now
        _configuration.Download.ScanLibraryAfterDownload = false;
        await _finisher.FinishAsync(CreateJob(), CreateResult("new", "new"), _subscriptionId);
        await _finisher.FinishAsync(CreateJob(), CreateResult("new", "new"), _subscriptionId);
        _finisher.ScanLibrary();
        Assert.DoesNotContain("scan", _steps);

        // Act: two jobs that end together both ask for it
        _configuration.Download.ScanLibraryAfterDownload = true;
        _finisher.ScanLibrary();
        _finisher.ScanLibrary();

        // Assert
        Assert.Single(_steps, "scan");
    }

    [Fact]
    public void RegisterServices_ShouldShareTheFinisher()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Assert: otherwise the one that scans does not know about the files of the others
        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, service => service.ServiceType == typeof(IDownloadFinisher)).Lifetime);
    }

    private static DownloadJob CreateJob(params (string ItemId, string VideoUrl)[] replaced) => new()
    {
        ItemId = "id",
        ReplacedItems = replaced,
        Title = "Film",
        ItemInfo = new VideoInfo { Title = "Film", Language = "eng" },
        NfoMetadata = new NfoDTO { Title = "Film", FilePath = "/missing/Film.nfo" },
        DownloadItems =
        {
            new DownloadItem { SourceUrl = "https://ard.de/film.mp4", DestinationPath = "/missing/Film.mkv", JobType = DownloadType.FFmpegDownload },
            new DownloadItem { SourceUrl = "https://ard.de/film.vtt", DestinationPath = "/missing/Film.vtt", JobType = DownloadType.SubtitleDownload },
        },
    };

    private static DownloadJobResult CreateResult(string? video, string? subtitle)
    {
        var results = new List<DownloadItemResult>();
        Add(video, DownloadType.FFmpegDownload);
        Add(subtitle, DownloadType.SubtitleDownload);
        return new DownloadJobResult { Success = results.Count == 2 && results.All(result => result.Success), ItemResults = results };

        void Add(string? state, DownloadType type)
        {
            if (state is not null)
            {
                results.Add(new DownloadItemResult { DestinationPath = type == DownloadType.SubtitleDownload ? "/missing/Film.vtt" : "/missing/Film.mkv", JobType = type, Success = state != "failed", Skipped = state == "there" });
            }
        }
    }
}
