using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class EmbeddedMetadataReaderTests : IDisposable
{
    private readonly Mock<IFFmpegService> _ffmpegServiceMock;
    private readonly EmbeddedMetadataReader _reader;
    private readonly string _tempDir;

    public EmbeddedMetadataReaderTests()
    {
        _ffmpegServiceMock = new Mock<IFFmpegService>();
        _reader = new EmbeddedMetadataReader(_ffmpegServiceMock.Object, new MemoryCache(new MemoryCacheOptions()), new Mock<ILogger<EmbeddedMetadataReader>>().Object);
        _tempDir = Path.Combine(Path.GetTempPath(), "mvdl-embedded-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task ReadAsync_ShouldReadMetadataFromStrmComment()
    {
        // Arrange
        var metadata = new MediaMetadata
        {
            Id = "abc/123=",
            OriginalTitle = "Folge 5: Zerrissen (S02/E05)",
            OriginalTopic = "Tatort",
            Channel = "ARD",
            Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
            DurationSeconds = 5400,
            WebsiteUrl = "https://www.ardmediathek.de/video/abc",
        };
        var path = Path.Combine(_tempDir, "S02E05 - Zerrissen.strm");
        await File.WriteAllTextAsync(path, "https://example.com/video.mp4" + Environment.NewLine + MediaMetadataKeys.StrmCommentPrefix + MediaMetadataKeys.Serialize(metadata));

        // Act
        var result = await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(metadata.Id, result!.Id);
        Assert.Equal(metadata.OriginalTitle, result.OriginalTitle);
        Assert.Equal(metadata.OriginalTopic, result.OriginalTopic);
        Assert.Equal(metadata.Channel, result.Channel);
        Assert.Equal(metadata.Timestamp, result.Timestamp);
        Assert.Equal(metadata.DurationSeconds, result.DurationSeconds);
        Assert.Equal(metadata.WebsiteUrl, result.WebsiteUrl);
        _ffmpegServiceMock.Verify(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<IProgress<double>?>()), Times.Never);
    }

    [Theory]
    [InlineData(0, "", false, 1)]
    [InlineData(0, "", true, 2)] // the file was replaced
    [InlineData(-1, "FFprobe path is not configured.", false, 2)] // that may be different the next time
    [InlineData(1, "video.mkv: Invalid data found when processing input", false, 1)] // damaged
    public async Task ReadAsync_ShouldLookIntoAFileOnlyOnce(int exitCode, string error, bool isReplaced, int expected)
    {
        // Arrange
        var path = Path.Combine(_tempDir, "S02E05 - Zerrissen.mkv");
        await File.WriteAllTextAsync(path, "video");
        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((exitCode, "{}", error));

        // Act
        await _reader.ReadAsync(path, CancellationToken.None);
        if (isReplaced)
        {
            await File.WriteAllTextAsync(path, "another video");
        }

        await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        _ffmpegServiceMock.Verify(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()), Times.Exactly(expected));
    }

    [Fact]
    public async Task ReadAsync_ShouldReturnNull_WhenStrmHasNoMetadataComment()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "plain.strm");
        await File.WriteAllTextAsync(path, "https://example.com/video.mp4");

        // Act
        var result = await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task ReadAsync_ShouldProbeMatroskaFilesWithFfprobe()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mkv");
        await File.WriteAllTextAsync(path, "not really a video");
        const string ffprobeOutput = "{\"format\":{\"tags\":{\"MEDIATHEKVIEWDL\":\"{\\\"id\\\":\\\"abc\\\",\\\"originalTopic\\\":\\\"Tatort\\\",\\\"seasonNumber\\\":2}\",\"ENCODER\":\"Lavf60\"}}}";
        IEnumerable<string>? capturedArgs = null;
        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .Callback((IEnumerable<string> args, CancellationToken _, bool _, IProgress<double>? _) => capturedArgs = args)
            .ReturnsAsync((0, ffprobeOutput, string.Empty));

        // Act
        var result = await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("abc", result!.Id);
        Assert.Equal("Tatort", result.OriginalTopic);
        Assert.Equal(2, result.SeasonNumber);
        Assert.NotNull(capturedArgs);
        Assert.Equal(path, capturedArgs!.Last());
    }

    [Fact]
    public async Task ReadAsync_ShouldNotMixUpFiles_ThatOnlyDifferInTheName()
    {
        // Arrange
        var paths = new[] { "a.mkv", "b.mkv" }.Select(name => Path.Combine(_tempDir, name)).ToList();
        foreach (var path in paths)
        {
            await File.WriteAllTextAsync(path, "video");
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc));
        }

        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((IEnumerable<string> args, CancellationToken _, bool _, IProgress<double>? _) =>
                (0, $"{{\"format\":{{\"tags\":{{\"MediathekViewDL\":\"{{\\\"id\\\":\\\"{Path.GetFileName(args.Last())}\\\"}}\"}}}}}}", string.Empty));

        // Act
        var ids = new[] { await _reader.ReadAsync(paths[0], CancellationToken.None), await _reader.ReadAsync(paths[1], CancellationToken.None) }.Select(metadata => metadata?.Id);

        // Assert
        Assert.Equal(["a.mkv", "b.mkv"], ids);
    }

    [Theory]
    [InlineData(1, "video.mkv: Invalid data found when processing input", false)] // damaged: it does not get better by waiting
    [InlineData(1, "video.mkv: Input/output error", false)] // cut off in its first bytes, but they can be read
    [InlineData(137, "", true)] // ended by the system
    [InlineData(-1, "FFprobe path is not configured.", true)]
    [InlineData(null, "", true)] // ffprobe took too long
    public async Task TryReadAsync_ShouldTellWhetherItIsWorthWaiting(int? exitCode, string error, bool expected)
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mkv");
        await File.WriteAllTextAsync(path, "x");
        var setup = _ffmpegServiceMock.Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()));
        if (exitCode is not { } code)
        {
            setup.ThrowsAsync(new OperationCanceledException());
        }
        else
        {
            setup.ReturnsAsync((code, string.Empty, error));
        }

        // Act
        var (metadata, isUnreadable) = await _reader.TryReadAsync(path, CancellationToken.None);

        // Assert
        Assert.Null(metadata);
        Assert.Equal(expected, isUnreadable);
    }

    [NotAsRootFact]
    public async Task TryReadAsync_ShouldWait_WhenTheFileCannotBeOpened()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mkv");
        await File.WriteAllTextAsync(path, "x");
        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((1, string.Empty, "video.mkv: Permission denied"));
        using var locked = OperatingSystem.IsWindows() ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
        }

        // Act
        var (_, isUnreadable) = await _reader.TryReadAsync(path, CancellationToken.None);

        // Assert
        Assert.True(isUnreadable);
    }

    [Fact]
    public async Task ReadAsync_ShouldReturnNull_WhenFfprobeFails()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "broken.mkv");
        await File.WriteAllTextAsync(path, "x");
        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((1, string.Empty, "Invalid data"));

        // Act
        var result = await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        Assert.Null(result);
    }

    [Theory]
    [InlineData("video.mp4")]
    [InlineData("missing.mkv")]
    public async Task ReadAsync_ShouldReturnNull_WhenFileIsMissingOrUnsupported(string fileName)
    {
        // Arrange
        var path = Path.Combine(_tempDir, fileName);
        if (fileName.EndsWith(".mp4", StringComparison.Ordinal))
        {
            await File.WriteAllTextAsync(path, "x");
        }

        // Act
        var result = await _reader.ReadAsync(path, CancellationToken.None);

        // Assert
        Assert.Null(result);
        _ffmpegServiceMock.Verify(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<IProgress<double>?>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"format\":{}}")]
    [InlineData("{\"format\":{\"tags\":{\"MediathekViewDL\":\"{invalid\"}}}")]
    public void ParseFfprobeTags_ShouldReturnNull_WhenOutputHasNoValidMetadata(string output)
    {
        // Arrange
        // (output is provided by the test data)

        // Act
        var result = EmbeddedMetadataReader.ParseFfprobeTags(output);

        // Assert
        Assert.Null(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_ShouldNotWaitForEver(bool isCancelled)
    {
        // Arrange: ffprobe hangs, for example on a stalled network drive
        var path = Path.Combine(_tempDir, "video.mkv");
        await File.WriteAllTextAsync(path, "video");
        _ffmpegServiceMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .Returns(async (IEnumerable<string> _, CancellationToken token, bool _, IProgress<double>? _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(20), token);
                return (0, string.Empty, string.Empty);
            });
        _reader.Timeout = isCancelled ? TimeSpan.FromSeconds(20) : TimeSpan.FromMilliseconds(50);
        using var cancellation = new CancellationTokenSource(isCancelled ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromSeconds(20));

        // Act
        var act = () => _reader.ReadAsync(path, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert: goes on without the metadata, unless Jellyfin cancels the search
        if (isCancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
        }
        else
        {
            Assert.Null(await act());
        }
    }
}
