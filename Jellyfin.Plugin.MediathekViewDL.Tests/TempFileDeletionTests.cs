using System.Runtime.Versioning;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// On Windows, a file can stay locked for a moment after ffmpeg was killed.
/// </summary>
public sealed class TempFileDeletionTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("deletion");
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly Mock<ILogger> _loggerMock = new();

    public void Dispose() => _folder.Delete(recursive: true);

    [NotAsRootTheory]
    [InlineData(DownloadType.FFmpegDownload)]
    [InlineData(DownloadType.AudioExtraction)]
    public async Task ExecuteAsync_ShouldDeleteThePartialFile_WhenItIsStillLockedAfterACancellation(DownloadType type)
    {
        // Arrange
        Task unlocking = Task.CompletedTask;
        bool SavePartially(string path)
        {
            File.WriteAllText(path, "partial");
            var fileLock = Lock(path);
            unlocking = Task.Run(async () =>
            {
                await Task.Delay(400);
                fileLock.Dispose();
            });
            throw new OperationCanceledException();
        }

        _ffmpegMock
            .Setup(x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<MediaMetadata?>(), It.IsAny<BaseDownloadSettings?>()))
            .ReturnsAsync((string _, string path, double _, IProgress<double> _, CancellationToken _, MediaMetadata? _, BaseDownloadSettings? _) => SavePartially(path));
        _ffmpegMock
            .Setup(x => x.ExtractAudioFromWebAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<MediaMetadata?>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, string _, bool _, bool _, string? _, IProgress<double> _, CancellationToken _, MediaMetadata? _) => SavePartially(path));
        var item = new DownloadItem { SourceUrl = "https://ard.de/video.mp4", DestinationPath = Path.Combine(_folder.FullName, "Film.mkv"), JobType = type };
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };

        // Act
        var success = await CreateHandler(type).ExecuteAsync(item, job, new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.False(success);
        Assert.Empty(_folder.GetFiles());
        await unlocking;
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPassOnTheQuality()
    {
        // Arrange
        var quality = new BaseDownloadSettings { MaxHeight = 720 };
        var item = new DownloadItem { SourceUrl = "https://arte.tv/video.m3u8", DestinationPath = Path.Combine(_folder.FullName, "Film.mkv"), JobType = DownloadType.FFmpegDownload, Quality = quality };
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };

        // Act
        await CreateHandler(DownloadType.FFmpegDownload).ExecuteAsync(item, job, new Progress<double>(), CancellationToken.None);

        // Assert
        _ffmpegMock.Verify(x => x.DownloadFileAsync(item.SourceUrl, It.IsAny<string>(), It.IsAny<double>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), null, quality), Times.Once);
    }

    [Theory]
    [InlineData("fra", null, true)] // not known: every other language counts as the original
    [InlineData("deu", null, false)]
    [InlineData("fra", false, false)] // dubbed
    [InlineData("fra", true, true)]
    public async Task ExecuteAsync_ShouldMarkTheOriginal(string language, bool? isOriginal, bool expected)
    {
        // Arrange
        var item = new DownloadItem { SourceUrl = "https://arte.tv/video.m3u8", DestinationPath = Path.Combine(_folder.FullName, "Film.mka"), JobType = DownloadType.AudioExtraction };
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = language, IsOriginal = isOriginal }, MediaMetadata = new MediaMetadata { Id = "film" } };

        // Act
        await CreateHandler(DownloadType.AudioExtraction).ExecuteAsync(item, job, new Progress<double>(), CancellationToken.None);

        // Assert
        _ffmpegMock.Verify(x => x.ExtractAudioFromWebAsync(item.SourceUrl, It.IsAny<string>(), language, expected, false, null, job.MediaMetadata, It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [NotAsRootFact]
    public async Task DeleteAsync_ShouldGiveUpWithOneWarning_WhenTheFileStaysLocked()
    {
        // Arrange
        var path = Path.Combine(_folder.FullName, "x.mvdl-tmp");
        await File.WriteAllTextAsync(path, "partial");

        // Act
        using (Lock(path))
        {
            await TempFileHelper.DeleteAsync(path, _loggerMock.Object, attempts: 2);
        }

        // Assert: it is left for the cleanup task
        Assert.True(File.Exists(path));
        VerifyWarnings(Times.Once());
    }

    [Fact]
    public async Task DeleteAsync_ShouldDoNothing_WithoutAFile()
    {
        // Act: the download was moved to its place
        await TempFileHelper.DeleteAsync(Path.Combine(_folder.FullName, "missing", "x.mvdl-tmp"), _loggerMock.Object);

        // Assert
        VerifyWarnings(Times.Never());
    }

    [Theory]
    [InlineData(false, "old", false)]
    [InlineData(false, null, true)]
    [InlineData(true, "old", true)]
    public async Task MoveAsync_ShouldOnlyReplaceAFile_WhenItIsTold(bool overwrite, string? existing, bool isMoved)
    {
        // Arrange
        var source = Path.Combine(_folder.CreateSubdirectory("temp").FullName, "x.mkv.mvdl-tmp");
        var library = _folder.CreateSubdirectory("library");
        var destination = Path.Combine(library.FullName, "Film.mkv");
        await File.WriteAllTextAsync(source, "new");
        if (existing is not null)
        {
            await File.WriteAllTextAsync(destination, existing);
        }

        // Act
        var exception = await Record.ExceptionAsync(() => TempFileHelper.MoveAsync(source, destination, _loggerMock.Object, overwrite));

        // Assert
        Assert.Equal(isMoved, exception is null);
        Assert.Equal(isMoved ? "new" : "old", await File.ReadAllTextAsync(destination));
        Assert.Single(library.GetFiles());
    }

    [Fact]
    public async Task MoveAsync_ShouldLeaveNothing_WhenTheCopyBreaksOff()
    {
        // Arrange: to another drive, .NET copies the file, and half of it stays there when the drive is full
        var source = Path.Combine(_folder.FullName, "x.mkv.mvdl-tmp");
        var library = _folder.CreateSubdirectory("library");
        await File.WriteAllTextAsync(source, "a whole video");

        // Act
        var act = () => TempFileHelper.MoveAsync(source, Path.Combine(library.FullName, "Film.mkv"), _loggerMock.Object, move: (_, target) =>
        {
            File.WriteAllText(target, "a whole");
            throw new IOException("No space left on device");
        });

        // Assert
        await Assert.ThrowsAsync<IOException>(act);
        Assert.Empty(library.GetFiles());
    }

    [Fact]
    public async Task MoveAsync_ShouldMoveToAnotherDrive()
    {
        // Arrange: on Linux, this is a drive of its own
        var source = Path.Combine(Directory.Exists("/dev/shm") ? "/dev/shm" : _folder.CreateSubdirectory("temp").FullName, $"{Guid.NewGuid()}.mkv.mvdl-tmp");
        var destination = Path.Combine(_folder.FullName, "Film.mkv");
        await File.WriteAllBytesAsync(source, new byte[3_000_000]);

        // Act
        await TempFileHelper.MoveAsync(source, destination, _loggerMock.Object);

        // Assert
        Assert.False(File.Exists(source));
        Assert.Equal(3_000_000, Assert.Single(_folder.GetFiles()).Length);
    }

    // Elsewhere, an open file can be deleted, but not from a folder without write permission.
    private static IDisposable Lock(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        return new ReadOnlyFolder(Path.GetDirectoryName(path)!);
    }

    private IDownloadHandler CreateHandler(DownloadType type)
    {
        var configuration = new PluginConfiguration();
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(configuration);
        configurationMock.Setup(x => x.Configuration).Returns(configuration);
        var paths = Mock.Of<IServerApplicationPaths>();
        return type == DownloadType.FFmpegDownload
            ? new FFmpegDownloadHandler(Mock.Of<ILogger<FFmpegDownloadHandler>>(), _ffmpegMock.Object, configurationMock.Object, paths)
            : new AudioExtractionHandler(Mock.Of<ILogger<AudioExtractionHandler>>(), _ffmpegMock.Object, configurationMock.Object, paths);
    }

    private void VerifyWarnings(Times times) => _loggerMock.Verify(
        x => x.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
        times);

    [UnsupportedOSPlatform("windows")]
    private sealed class ReadOnlyFolder : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _mode;

        public ReadOnlyFolder(string path)
        {
            _path = path;
            _mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose() => File.SetUnixFileMode(_path, _mode);
    }
}
