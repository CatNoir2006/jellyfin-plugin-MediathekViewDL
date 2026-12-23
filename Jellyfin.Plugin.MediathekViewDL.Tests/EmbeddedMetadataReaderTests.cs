using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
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
        _reader = new EmbeddedMetadataReader(_ffmpegServiceMock.Object, new Mock<ILogger<EmbeddedMetadataReader>>().Object);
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
