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
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// A video with a subtitle, from the queue to the library scan. Only the transfer and the free space are made up.
/// </summary>
public sealed class DownloadWithoutSpaceTests : IDisposable
{
    private const long MiB = 1024 * 1024;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("no-space");
    private readonly Mock<ILibraryManager> _libraryManagerMock = new();
    private readonly ServiceProvider _services;
    private long _freeSpace;
    private long _freeSpaceDuringTheVideo;
    private bool _videoFails;

    public DownloadWithoutSpaceTests()
    {
        var configuration = new PluginConfiguration { Download = { MinFreeDiskSpaceBytes = 40 * MiB, ScanLibraryAfterDownload = true } };
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(configuration);

        var validationMock = new Mock<IUrlValidationService>();
        validationMock.Setup(x => x.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var sizeMock = new Mock<IDownloadSizeEstimator>();
        sizeMock.Setup(x => x.EstimateAsync("https://ard.de/video.mp4", It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>())).ReturnsAsync(27 * MiB);

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configurationMock.Object)
            .AddSingleton(validationMock.Object)
            .AddSingleton(sizeMock.Object)
            .AddSingleton(_libraryManagerMock.Object)
            .AddSingleton(Mock.Of<IHlsLiveStreamDetector>())
            .AddSingleton(Mock.Of<IEmbeddedMetadataReader>())
            .AddSingleton(Mock.Of<INfoService>())
            .AddSingleton(Mock.Of<IDownloadHistoryRepository>())
            .AddSingleton<IDiskSpaceGuard>(new Guard(configurationMock.Object, () => Volatile.Read(ref _freeSpace)) { CheckInterval = TimeSpan.FromMilliseconds(10) })
            .AddSingleton(CreateHandler(DownloadType.FFmpegDownload, async (item, token) =>
            {
                var runsOut = _freeSpaceDuringTheVideo < Interlocked.Exchange(ref _freeSpace, _freeSpaceDuringTheVideo);

                // If the space runs out, the video goes on until somebody ends it, however busy the machine is.
                await Task.Delay(runsOut ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(200), token);
                if (_videoFails)
                {
                    return false;
                }

                await File.WriteAllTextAsync(item.DestinationPath, "video", token);
                return true;
            }))
            .AddSingleton(CreateHandler(DownloadType.SubtitleDownload, async (item, token) =>
            {
                await File.WriteAllTextAsync(item.DestinationPath, "subtitle", token);
                return true;
            }))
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
    [InlineData(60, 60)] // does not fit
    [InlineData(80, 30)] // runs out meanwhile
    public async Task Download_ShouldNotSaveTheSubtitleAlone_WhenTheSpaceIsMissing(long freeMiB, long freeMiBDuringTheVideo)
    {
        // Act
        var download = await DownloadAsync(freeMiB, freeMiBDuringTheVideo);

        // Assert: nothing saved, nothing to scan
        Assert.Equal(DownloadStatus.Failed, download.Status);
        Assert.StartsWith("Nicht genügend freier Speicherplatz", Assert.Single(download.ItemResults!).ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_folder.GetFiles());
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Never);
    }

    [Fact]
    public async Task Download_ShouldSaveBothFiles_WithEnoughSpace()
    {
        // Act
        var download = await DownloadAsync(80, 80);

        // Assert
        Assert.Equal(DownloadStatus.Finished, download.Status);
        Assert.Equal(["Film.mkv", "Film.vtt"], _folder.GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal));
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Once);
    }

    [Fact]
    public async Task Download_ShouldStillSaveTheSubtitle_WhenTheVideoFailsForAnotherReason()
    {
        // Arrange
        _videoFails = true;

        // Act
        var download = await DownloadAsync(80, 80);

        // Assert
        Assert.Equal(DownloadStatus.Failed, download.Status);
        Assert.Equal("Film.vtt", Assert.Single(_folder.GetFiles()).Name);
    }

    private static IDownloadHandler CreateHandler(DownloadType type, Func<DownloadItem, CancellationToken, Task<bool>> save)
    {
        var handlerMock = new Mock<IDownloadHandler>();
        handlerMock.Setup(x => x.CanHandle(type)).Returns(true);
        handlerMock
            .Setup(x => x.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem item, DownloadJob _, IProgress<double> _, CancellationToken token) => save(item, token));
        return handlerMock.Object;
    }

    private async Task<ActiveDownload> DownloadAsync(long freeMiB, long freeMiBDuringTheVideo)
    {
        _freeSpace = freeMiB * MiB;
        _freeSpaceDuringTheVideo = freeMiBDuringTheVideo * MiB;
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film" } };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.mp4", DestinationPath = Path.Combine(_folder.FullName, "Film.mkv"), JobType = DownloadType.FFmpegDownload });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.vtt", DestinationPath = Path.Combine(_folder.FullName, "Film.vtt"), JobType = DownloadType.SubtitleDownload });

        var queue = _services.GetRequiredService<IDownloadQueueManager>();
        queue.QueueJob(job);
        var download = Assert.Single(queue.GetActiveDownloads());
        for (var i = 0; i < 1000 && download.Status is not (DownloadStatus.Finished or DownloadStatus.Failed or DownloadStatus.Cancelled); i++)
        {
            await Task.Delay(10);
        }

        // The scan follows after the status.
        await Task.Delay(200);
        return download;
    }

    private sealed class Guard(IConfigurationProvider configurationProvider, Func<long> getFreeSpace)
        : DiskSpaceGuard(configurationProvider, Mock.Of<IServerApplicationPaths>(), Mock.Of<ILogger<DiskSpaceGuard>>())
    {
        protected override long? GetFreeSpace(string directory) => getFreeSpace();
    }
}
