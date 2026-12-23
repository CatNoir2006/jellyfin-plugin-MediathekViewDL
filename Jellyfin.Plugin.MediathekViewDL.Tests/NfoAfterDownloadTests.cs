using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Finishing;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// A video with a subtitle and an NFO file, from the queue to the library scan. Only the transfer is made up.
/// </summary>
public sealed class NfoAfterDownloadTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nfo");
    private readonly Mock<ILibraryManager> _libraryManagerMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly ServiceProvider _services;
    private readonly List<string> _failing = [];
    private Action _duringTheSubtitle = () => { };

    public NfoAfterDownloadTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration { Download = { ScanLibraryAfterDownload = true } });

        var validationMock = new Mock<IUrlValidationService>();
        validationMock.Setup(x => x.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var diskSpaceMock = new Mock<IDiskSpaceGuard>();
        diskSpaceMock
            .Setup(x => x.Watch(It.IsAny<DownloadItem>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem _, CancellationToken token) => new DiskSpaceWatch(() => null, TimeSpan.FromHours(1), token));

        var handlerMock = new Mock<IDownloadHandler>();
        handlerMock.Setup(x => x.CanHandle(It.IsAny<DownloadType>())).Returns(true);
        handlerMock
            .Setup(x => x.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem item, DownloadJob _, IProgress<double> _, CancellationToken token) => SaveAsync(item, token));

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configurationMock.Object)
            .AddSingleton(validationMock.Object)
            .AddSingleton(diskSpaceMock.Object)
            .AddSingleton(handlerMock.Object)
            .AddSingleton(_libraryManagerMock.Object)
            .AddSingleton(Mock.Of<IDownloadSizeEstimator>())
            .AddSingleton(Mock.Of<IHlsLiveStreamDetector>())
            .AddSingleton(_historyMock.Object)
            .AddSingleton<INfoService, NfoService>()
            .AddSingleton<IDownloadManager, DownloadManager>()
            .AddSingleton<IDownloadFinisher, DownloadFinisher>()
            .AddSingleton<IDownloadQueueManager, DownloadQueueManager>()
            .BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData(DownloadType.FFmpegDownload)]
    [InlineData(DownloadType.AudioExtraction)]
    [InlineData(DownloadType.StreamingUrl)]
    public async Task Download_ShouldWriteTheNfoOnce_WhenTheSubtitleFailsEveryTime(DownloadType type)
    {
        // Arrange
        _failing.Add("Film.vtt");

        // Act
        var first = await DownloadAsync(type);
        var filesAfterFirst = GetFiles();
        await DownloadAsync(type);
        await DownloadAsync(type);

        // Assert: only the first run has something new to scan
        Assert.Equal(DownloadStatus.Failed, first.Status);
        Assert.Equal(["Film.mkv", "Film.nfo"], filesAfterFirst);
        Assert.Equal(filesAfterFirst, GetFiles());
        VerifyScans(1);
    }

    [Fact]
    public async Task Download_ShouldAddAMissingNfoAndScan_WhenTheVideoIsThereAlready()
    {
        // Arrange: a video from before this was fixed
        _failing.Add("Film.vtt");
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "Film.mkv"), "video");

        // Act
        await DownloadAsync();

        // Assert
        Assert.Equal(["Film.mkv", "Film.nfo"], GetFiles());
        VerifyScans(1);
    }

    [Fact]
    public async Task Download_ShouldNotWriteAnNfo_WhenTheVideoFails()
    {
        // Arrange
        _failing.Add("Film.mkv");

        // Act
        await DownloadAsync();

        // Assert
        Assert.Equal(["Film.vtt"], GetFiles());
    }

    [Fact]
    public async Task Download_ShouldKeepAnExistingNfo()
    {
        // Arrange: edited by the user
        var nfo = Path.Combine(_folder.FullName, "Film.nfo");
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "Film.mkv"), "video");
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "Film.vtt"), "subtitle");
        await File.WriteAllTextAsync(nfo, "mine");

        // Act
        var download = await DownloadAsync();

        // Assert
        Assert.Equal(DownloadStatus.Finished, download.Status);
        Assert.Equal("mine", await File.ReadAllTextAsync(nfo));
        VerifyScans(0);
    }

    [Fact]
    public async Task Download_ShouldNotScan_WhenTheNfoCannotBeWritten()
    {
        // Arrange
        _failing.Add("Film.vtt");
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "Film.mkv"), "video");

        // Act
        await DownloadAsync(nfoPath: Path.Combine(_folder.FullName, "missing", "Film.nfo"));

        // Assert
        VerifyScans(0);
    }

    [Fact]
    public async Task Download_ShouldLeaveTheNfo_WhenItIsCancelledDuringTheSubtitle()
    {
        // Arrange
        var queue = _services.GetRequiredService<IDownloadQueueManager>();
        _duringTheSubtitle = () => queue.CancelJob(Assert.Single(queue.GetActiveDownloads()).Id);

        // Act
        var download = await DownloadAsync();

        // Assert
        Assert.Equal(DownloadStatus.Cancelled, download.Status);
        Assert.Equal(["Film.mkv", "Film.nfo"], GetFiles());
        VerifyScans(1);
    }

    [Fact]
    public async Task Download_ShouldNotBeDone_WhenTheNfoCannotBeWritten()
    {
        // Act: everything else works
        var download = await DownloadAsync(nfoPath: Path.Combine(_folder.FullName, "missing", "Film.nfo"));

        // Assert: the next subscription run tries again
        Assert.Equal((DownloadStatus.Failed, "Die NFO-Datei konnte nicht geschrieben werden."), (download.Status, download.ErrorMessage));
        Assert.Equal(["Film.mkv", "Film.vtt"], GetFiles());
        _historyMock.VerifyNoOtherCalls();
        VerifyScans(1);
    }

    [Fact]
    public async Task Download_ShouldMakeUpForTheNfo_InTheNextRun()
    {
        // Arrange: the first run cannot write it
        var nfo = Path.Combine(_folder.FullName, "missing", "Film.nfo");
        await DownloadAsync(nfoPath: nfo);
        var video = File.GetLastWriteTimeUtc(Path.Combine(_folder.FullName, "Film.mkv"));
        Directory.CreateDirectory(Path.GetDirectoryName(nfo)!);

        // Act
        var second = await DownloadAsync(nfoPath: nfo);

        // Assert: without downloading the video again
        Assert.Equal((DownloadStatus.Finished, 100.0), (second.Status, second.Progress));
        Assert.True(File.Exists(nfo));
        Assert.Equal(video, File.GetLastWriteTimeUtc(Path.Combine(_folder.FullName, "Film.mkv")));
        Assert.Equal(2, _historyMock.Invocations.Count);
        VerifyScans(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Download_ShouldBeInTheHistoryOfItsSubscription(bool hasSubscription)
    {
        // Arrange
        Guid? subscriptionId = hasSubscription ? Guid.NewGuid() : null;

        // Act
        await DownloadAsync(subscriptionId: subscriptionId);

        // Assert: otherwise the subscription downloads it again and again
        _historyMock.Verify(x => x.AddAsync("https://ard.de/video.mp4", "film", subscriptionId ?? Guid.Empty, Path.Combine(_folder.FullName, "Film.mkv"), "Film", It.IsAny<string?>()), Times.Once);
        _historyMock.Verify(x => x.AddAsync("https://ard.de/video.vtt", "film", subscriptionId ?? Guid.Empty, Path.Combine(_folder.FullName, "Film.vtt"), "Film", It.IsAny<string?>()), Times.Once);
        _historyMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Download_ShouldFail_WhenTheHistoryCannotBeWritten()
    {
        // Arrange
        _historyMock
            .Setup(x => x.AddAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .ThrowsAsync(new InvalidOperationException("database is locked"));

        // Act
        var download = await DownloadAsync();

        // Assert: the next run tries again, but the files are there to be scanned
        Assert.Equal((DownloadStatus.Failed, "database is locked"), (download.Status, download.ErrorMessage));
        Assert.Equal(2, download.ItemResults?.Count);
        VerifyScans(1);
    }

    [Fact]
    public async Task Download_ShouldBeInTheHistory_BeforeItCountsAsFinished()
    {
        // Arrange
        var queue = _services.GetRequiredService<IDownloadQueueManager>();
        var statusWhenSaved = new List<DownloadStatus>();
        _historyMock
            .Setup(x => x.AddAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(Task.CompletedTask)
            .Callback(() => statusWhenSaved.Add(Assert.Single(queue.GetActiveDownloads()).Status));

        // Act
        var download = await DownloadAsync();

        // Assert: otherwise a subscription run in between would queue it once more
        Assert.Equal(DownloadStatus.Finished, download.Status);
        Assert.Equal(2, statusWhenSaved.Count);
        Assert.DoesNotContain(DownloadStatus.Finished, statusWhenSaved);
    }

    private async Task<bool> SaveAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        if (item.JobType == DownloadType.SubtitleDownload)
        {
            _duringTheSubtitle();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_failing.Contains(Path.GetFileName(item.DestinationPath)))
        {
            return false;
        }

        await File.WriteAllTextAsync(item.DestinationPath, "content", cancellationToken);
        return true;
    }

    private async Task<ActiveDownload> DownloadAsync(DownloadType type = DownloadType.FFmpegDownload, string? nfoPath = null, Guid? subscriptionId = null)
    {
        var job = new DownloadJob
        {
            ItemId = "film",
            Title = "Film",
            ItemInfo = new VideoInfo { Title = "Film" },
            NfoMetadata = new NfoDTO { Title = "Film", FilePath = nfoPath ?? Path.Combine(_folder.FullName, "Film.nfo") },
        };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.mp4", DestinationPath = Path.Combine(_folder.FullName, "Film.mkv"), JobType = type });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.vtt", DestinationPath = Path.Combine(_folder.FullName, "Film.vtt"), JobType = DownloadType.SubtitleDownload });

        var queue = _services.GetRequiredService<IDownloadQueueManager>();
        queue.QueueJob(job, subscriptionId);
        var download = Assert.Single(queue.GetActiveDownloads(), x => ReferenceEquals(x.Job, job));
        for (var i = 0; i < 1000 && download.Status is not (DownloadStatus.Finished or DownloadStatus.Failed or DownloadStatus.Cancelled); i++)
        {
            await Task.Delay(10);
        }

        // The scan follows after the status.
        await Task.Delay(100);
        return download;
    }

    private string[] GetFiles() => _folder.GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal).ToArray();

    private void VerifyScans(int count) => _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Exactly(count));
}
