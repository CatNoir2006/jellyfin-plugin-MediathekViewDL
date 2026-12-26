using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadManagerTests
{
    private readonly Mock<ILogger<DownloadManager>> _loggerMock;
    private readonly Mock<IFileDownloader> _fileDownloaderMock;
    private readonly Mock<IUrlValidationService> _validationServiceMock;
    private readonly Mock<IHlsLiveStreamDetector> _liveStreamDetectorMock = new();
    private readonly Mock<IDownloadSizeEstimator> _sizeEstimatorMock = new();
    private readonly Mock<IDiskSpaceGuard> _diskSpaceGuardMock = new();
    private string? _shortageWhileRunning;
    private readonly DownloadManager _downloadManager;

    private readonly Mock<IEmbeddedMetadataReader> _metadataReaderMock = new();

    public DownloadManagerTests()
    {
        _loggerMock = new Mock<ILogger<DownloadManager>>();
        _fileDownloaderMock = new Mock<IFileDownloader>();
        _validationServiceMock = new Mock<IUrlValidationService>();

        var handler = _fileDownloaderMock.As<IDownloadHandler>();
        handler.Setup(h => h.CanHandle(It.IsAny<DownloadType>())).Returns(true);
        handler.Setup(h => h.ExecuteAsync(
                It.IsAny<DownloadItem>(),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _downloadManager = new DownloadManager(
            _loggerMock.Object,
            new[] { handler.Object },
            _validationServiceMock.Object,
            _liveStreamDetectorMock.Object,
            _sizeEstimatorMock.Object,
            _diskSpaceGuardMock.Object,
            _metadataReaderMock.Object);
        _diskSpaceGuardMock
            .Setup(g => g.Watch(It.IsAny<DownloadItem>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem _, CancellationToken token) => new DiskSpaceWatch(() => _shortageWhileRunning, TimeSpan.FromMilliseconds(10), token));
    }

    private static DownloadJob CreateJob(string sourceUrl, string destPath, DownloadType type = DownloadType.SubtitleDownload)
    {
        return new DownloadJob
        {
            ItemId = "test-item",
            ItemInfo = new VideoInfo { Title = "Test Video" },
            Title = "Test Video",
            DownloadItems =
            {
                new DownloadItem
                {
                    SourceUrl = sourceUrl,
                    DestinationPath = destPath,
                    JobType = type
                }
            }
        };
    }

    [Theory]
    [InlineData(DownloadType.FFmpegDownload, 4711L)]
    [InlineData(DownloadType.AudioExtraction, null)] // only a small part of the video is saved
    public async Task ExecuteJobAsync_ShouldNotStart_WithoutEnoughDiskSpace(DownloadType type, long? expectedSize)
    {
        // Arrange
        var job = CreateValidJob(type);
        job.MediaMetadata = new MediaMetadata { DurationSeconds = 90 };
        _sizeEstimatorMock.Setup(e => e.EstimateAsync("https://ard.de/video.mp4", TimeSpan.FromSeconds(90), It.IsAny<CancellationToken>())).ReturnsAsync(4711);
        _diskSpaceGuardMock.Setup(g => g.FindShortage(Assert.Single(job.DownloadItems), expectedSize)).Returns("Platte voll");

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        AssertFailure("Platte voll", result);
        VerifyHandler(Times.Never());
    }

    [Theory]
    [InlineData(DownloadType.SubtitleDownload)] // checked by the file downloader
    [InlineData(DownloadType.StreamingUrl)]
    public async Task ExecuteJobAsync_ShouldNotCheckTheDiskSpace_ForSmallFiles(DownloadType type)
    {
        // Act
        var result = await _downloadManager.ExecuteJobAsync(CreateValidJob(type), Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _diskSpaceGuardMock.VerifyNoOtherCalls();
        _sizeEstimatorMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)] // the handlers catch the cancellation
    [InlineData(false)]
    public async Task ExecuteJobAsync_ShouldSayWhy_WhenTheDiskSpaceRunsOutMeanwhile(bool handlerCatches)
    {
        // Arrange
        SetupHandler(async token =>
        {
            _shortageWhileRunning = "Platte voll";
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                return true;
            }
            catch (OperationCanceledException) when (handlerCatches)
            {
                return false;
            }
        });

        // Act
        var result = await _downloadManager.ExecuteJobAsync(CreateValidJob(DownloadType.FFmpegDownload), Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        AssertFailure("Platte voll", result);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotBlameTheDiskSpace_WhenTheUserCancels()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        SetupHandler(async token =>
        {
            await cancellation.CancelAsync();
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return true;
        });

        // Act
        var result = await _downloadManager.ExecuteJobAsync(CreateValidJob(DownloadType.FFmpegDownload), Mock.Of<IProgress<double>>(), cancellation.Token);

        // Assert
        Assert.Equal((false, true, null), (result.Success, result.IsCancelled, result.ErrorMessage));
        Assert.Empty(result.ItemResults);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotStartTheNextFile_WhenItIsCancelledInBetween()
    {
        // Arrange: too late to stop the video
        using var cancellation = new CancellationTokenSource();
        var job = CreateValidJob(DownloadType.StreamingUrl);
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.vtt", DestinationPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.vtt"), JobType = DownloadType.SubtitleDownload });
        SetupHandler(async _ =>
        {
            await cancellation.CancelAsync();
            return true;
        });

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), cancellation.Token);

        // Assert
        Assert.Equal((false, true), (result.Success, result.IsCancelled));
        Assert.True(Assert.Single(result.ItemResults).Success);
        VerifyHandler(Times.Once());
    }

    [Theory]
    [InlineData("cancelled", true, null)]
    [InlineData("cancelled, but the handler says failed", true, null)]
    [InlineData("time out of a request", false, "too slow")]
    [InlineData("error", false, "broken")]
    public async Task ExecuteJobAsync_ShouldReportWhatWasSaved_WhenItIsStopped(string end, bool isCancelled, string? expectedMessage)
    {
        // Arrange: the video is there when the subtitle goes wrong
        using var cancellation = new CancellationTokenSource();
        var job = CreateValidJob(DownloadType.StreamingUrl);
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://ard.de/video.vtt", DestinationPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.vtt"), JobType = DownloadType.SubtitleDownload });
        var calls = 0;
        SetupHandler(async token =>
        {
            if (++calls == 1)
            {
                return true;
            }

            if (isCancelled)
            {
                await cancellation.CancelAsync();
            }

            return end switch
            {
                "cancelled" => throw new OperationCanceledException(token),
                "time out of a request" => throw new TaskCanceledException("too slow"),
                "error" => throw new InvalidOperationException("broken"),
                _ => false,
            };
        });

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), cancellation.Token);

        // Assert
        Assert.Equal((false, isCancelled, expectedMessage), (result.Success, result.IsCancelled, result.ErrorMessage));
        Assert.Equal(DownloadType.StreamingUrl, Assert.Single(result.ItemResults, item => item.Success).JobType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteJobAsync_ShouldReportTheUsualResult_WithEnoughDiskSpace(bool success)
    {
        // Arrange
        SetupHandler(_ => Task.FromResult(success));

        // Act
        var result = await _downloadManager.ExecuteJobAsync(CreateValidJob(DownloadType.FFmpegDownload), Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.Equal(success, result.Success);
        Assert.Equal(success ? null : "Download fehlgeschlagen (FFmpegDownload)", Assert.Single(result.ItemResults).ErrorMessage);
    }

    private DownloadJob CreateValidJob(DownloadType type)
    {
        _validationServiceMock.Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        return CreateJob("https://ard.de/video.mp4", Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp"), type);
    }

    private void SetupHandler(Func<CancellationToken, Task<bool>> execute) => _fileDownloaderMock.As<IDownloadHandler>()
        .Setup(h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
        .Returns((DownloadItem _, DownloadJob _, IProgress<double> _, CancellationToken token) => execute(token));

    private void VerifyHandler(Times times) => _fileDownloaderMock.As<IDownloadHandler>().Verify(
        h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()), times);

    private static void AssertFailure(string expectedMessage, DownloadJobResult result)
    {
        Assert.False(result.Success);
        var item = Assert.Single(result.ItemResults);
        Assert.Equal((false, expectedMessage), (item.Success, item.ErrorMessage));
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationReturnsFalse_SkipsHandlerAndReturnsFalse()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/deleted.mp4", destPath, DownloadType.FFmpegDownload);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/deleted.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, null, false)] // the broadcaster has trouble, the next run tries again
    [InlineData(false, true, false)]
    public async Task ExecuteJobAsync_ShouldBeContentWithoutTheSubtitle_OnlyIfTheBroadcasterDoesNotHaveIt(bool hasVideo, bool? isSubtitleGone, bool expected)
    {
        // Arrange
        const string Video = "https://ard.de/video.mp4", Subtitle = "https://ard.de/video.vtt", Other = "https://ard.de/video.ttml";
        var job = CreateJob(Video, Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.mkv"), DownloadType.FFmpegDownload);
        foreach (var url in new[] { Subtitle, Other })
        {
            job.DownloadItems.Add(new DownloadItem { SourceUrl = url, DestinationPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.vtt"), JobType = DownloadType.SubtitleDownload });
        }

        _validationServiceMock.Setup(s => s.ValidateUrlAsync(Video, It.IsAny<CancellationToken>())).ReturnsAsync(hasVideo);
        _validationServiceMock.Setup(s => s.ValidateUrlAsync(Other, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _validationServiceMock.Setup(s => s.ValidateUrlAsync(Subtitle, It.IsAny<CancellationToken>()))
            .Returns(() => isSubtitleGone == true ? Task.FromResult(false) : Task.FromException<bool>(new HttpRequestException("503")));

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.Equal(expected, result.Success);
        Assert.Equal([hasVideo, false, true], result.ItemResults.Select(item => item.Success));
        Assert.Equal(isSubtitleGone == true ? "Der Sender hat diesen Untertitel nicht (mehr)." : "URL-Validierung fehlgeschlagen: 503", result.ItemResults[1].ErrorMessage);
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationThrowsException_SkipsHandlerAndReturnsFalse()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/video.mp4", destPath);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/video.mp4", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Server returned 404"));

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationSucceeds_ExecutesHandler()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/video.mp4", destPath);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/video.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.SourceUrl == "https://ard.de/video.mp4"),
                job,
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_FileAlreadyExists_SkipsDownload()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        File.WriteAllText(destPath, "existing content");
        try
        {
            var job = CreateJob("https://ard.de/video.mp4", destPath);

            _validationServiceMock
                .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.True(result.Success);
            _fileDownloaderMock.As<IDownloadHandler>().Verify(
                h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                    It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
                Times.Never());
        }
        finally
        {
            File.Delete(destPath);
        }
    }

    [Theory]
    [InlineData("fra", "deu", DownloadType.FFmpegDownload, false)] // it was saved after this job had been planned
    [InlineData("deu", "deu", DownloadType.FFmpegDownload, true)]
    [InlineData(null, "deu", DownloadType.FFmpegDownload, true)]
    [InlineData("?", "deu", DownloadType.FFmpegDownload, false)] // it cannot be read, so it could be any language
    [InlineData("fra", "deu", DownloadType.SubtitleDownload, true)]
    [InlineData("fra", "deu", DownloadType.AudioExtraction, true)] // the name says which language it is
    [InlineData("?", "deu", DownloadType.StreamingUrl, true)]
    [InlineData("und", "fra", DownloadType.FFmpegDownload, true)] // the original can be French
    [InlineData("und VO", "fra VF", DownloadType.FFmpegDownload, false)] // but not if arte says that there is a French one, too
    public async Task ExecuteJobAsync_ShouldNotTakeAnotherLanguageForItsOwn(string? existing, string wanted, DownloadType type, bool expected)
    {
        // Arrange
        var path = Path.GetTempFileName();
        try
        {
            _metadataReaderMock
                .Setup(r => r.TryReadAsync(path, It.IsAny<CancellationToken>()))
                .ReturnsAsync(existing == "?" ? new EmbeddedMetadata(null, IsUnreadable: true) : new EmbeddedMetadata(new MediaMetadata
                {
                    Id = "1",
                    Language = existing?.Split(' ')[0],
                    DownloadUrl = existing == "und VO" ? "https://manifest-arte.akamaized.net/Generate/b4e381c5/VO-STF/129848-012-A.m3u8" : string.Empty,
                }));
            var job = CreateJob("https://ard.de/video.mp4", path, type);
            job.MediaMetadata = new MediaMetadata { Id = "2", Language = wanted.Split(' ')[0], DownloadUrl = wanted == "fra VF" ? "https://manifest-arte.akamaized.net/Generate/b4e381c5/VF-STF/129848-012-A.m3u8" : string.Empty };

            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            var item = Assert.Single(result.ItemResults);
            Assert.Equal((expected, expected, expected), (result.Success, item.Success, item.Skipped));
            Assert.Equal(expected, string.IsNullOrEmpty(item.ErrorMessage));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("084085-282-A", DownloadType.FFmpegDownload, false)]
    [InlineData("084085-282-A", DownloadType.AudioExtraction, false)]
    [InlineData("084085-282-A", DownloadType.StreamingUrl, false)]
    [InlineData("084085-282-A", DownloadType.SubtitleDownload, true)]
    [InlineData("084085-283-A", DownloadType.FFmpegDownload, true)]
    [InlineData("084085-283-A", DownloadType.AudioExtraction, true)]
    [InlineData(null, DownloadType.FFmpegDownload, true)]
    [InlineData(null, DownloadType.StreamingUrl, true)]
    public async Task ExecuteJobAsync_ShouldNotTakeAnotherProgrammeForItsOwn(string? existing, DownloadType type, bool expected)
    {
        // Arrange: two subscriptions, or a download by hand, wanted the same name at the same time
        static MediaMetadata CreateNote(string? programme) => new() { Id = "1", Language = "deu", DurationSeconds = 130, WebsiteUrl = programme is null ? null : $"https://www.arte.tv/de/videos/{programme}/rendezvous-kultur/" };
        var path = Path.GetTempFileName();
        try
        {
            _metadataReaderMock
                .Setup(r => r.TryReadAsync(path, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EmbeddedMetadata(CreateNote(existing)));
            var job = CreateJob("https://arte.tv/video.mp4", path, type);
            job.MediaMetadata = CreateNote("084085-283-A");

            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert: otherwise it would get into the history without ever being downloaded
            Assert.Equal((expected, expected), (result.Success, Assert.Single(result.ItemResults).Skipped));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldUseZdfsOtherServer_WhenTheFileIsGoneOnOne()
    {
        // Arrange
        const string Dead = "https://rodlzdf-a.akamaihd.net/de/zdf/24/10/video_3360k_p36v17.mp4";
        const string Mirror = "https://nrodlzdf-a.akamaihd.net/de/zdf/24/10/video_3360k_p36v17.mp4";
        var job = CreateJob(Dead, "/tmp/nonexistent/test.mkv", DownloadType.FFmpegDownload);
        _validationServiceMock.Setup(v => v.ValidateUrlAsync(Dead, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _validationServiceMock.Setup(v => v.ValidateUrlAsync(Mirror, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.Is<DownloadItem>(i => i.SourceUrl == Mirror), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldSkipALiveStream_WithoutRecordingIt()
    {
        // Arrange - an announced programme still points at the broadcaster's live stream.
        const string Live = "https://example.org/live/master.m3u8";
        var job = CreateJob(Live, "/tmp/nonexistent/test.mkv", DownloadType.FFmpegDownload);
        _validationServiceMock.Setup(v => v.ValidateUrlAsync(Live, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _liveStreamDetectorMock.Setup(d => d.IsLiveStreamAsync(Live, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, new Progress<double>(), CancellationToken.None);

        // Assert - failed (not in the history), so the next run tries again.
        Assert.False(result.Success);
        Assert.Contains("Livestream", Assert.Single(result.ItemResults).ErrorMessage);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
