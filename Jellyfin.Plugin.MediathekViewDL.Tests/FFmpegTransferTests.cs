using System;
using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class FFmpegTransferTests
{
    private const string BrokenOffOutput =
        "Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'https://nrodlzdf-a.akamaihd.net/de/zdf/video.mp4':\n" +
        "  Duration: 02:00:03.56, start: 0.000000, bitrate: 6660 kb/s\n" +
        "size=       0kB time=-00:00:00.02 bitrate=  -0.0kbits/s speed=N/A    \r" +
        "size= 1200000kB time=00:24:10.12 bitrate=6660.0kbits/s speed=  48x    \r" +
        "[in#0/mov,mp4,m4a,3gp,3g2,mj2 @ 0x562accecee00] Error during demuxing: Input/output error\n" +
        "size= 2400000kB time=00:49:12.34 bitrate=6660.0kbits/s speed=  49x    \n";

    [Fact]
    public void FindShortfall_ReturnsLengths_WhenTransferBrokeOff()
    {
        // Arrange
        var output = BrokenOffOutput;

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.NotNull(shortfall);
        Assert.Equal(new TimeSpan(0, 2, 0, 3, 560), shortfall.Value.Expected);
        Assert.Equal(new TimeSpan(0, 0, 49, 12, 340), shortfall.Value.Reached);
    }

    [Fact]
    public void FindShortfall_ReturnsNull_WhenTransferIsComplete()
    {
        // Arrange
        var output = "  Duration: 00:01:00.00, start: 0.000000, bitrate: 226 kb/s\n" +
                     "size=     300kB time=00:00:30.00 bitrate= 226.5kbits/s speed= 300x    \r" +
                     "[out#0/matroska @ 0x1] video:1400kB audio:240kB\n" +
                     "size=    1660kB time=00:00:59.97 bitrate= 226.5kbits/s speed= 564x    \n";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.Null(shortfall);
    }

    [Fact]
    public void FindShortfall_ToleratesOnePercent_OnLongSources()
    {
        // Arrange: 50 s short of 2 h is less than 1 % (72 s)
        var output = "  Duration: 02:00:00.00, start: 0.000000\nsize= 1kB time=01:59:10.00 bitrate=1kbits/s\n";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.Null(shortfall);
    }

    [Fact]
    public void FindShortfall_ReportsMoreThanTenSecondsMissing_OnShortSources()
    {
        // Arrange
        var output = "  Duration: 00:02:00.00, start: 0.000000\nsize= 1kB time=00:01:45.00 bitrate=1kbits/s\n";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.NotNull(shortfall);
    }

    [Theory]
    // What ffmpeg prints, depending on its version, when the connection breaks off right after the header
    [InlineData("00:01:00.00", "size=       1kB time=N/A bitrate=N/A speed=N/A    \n")]
    [InlineData("00:01:00.00", "size=       1kB time=-00:00:00.02 bitrate=N/A speed=N/A    \n")]
    [InlineData("00:01:00.00", "frame=    0 fps=0.0 q=-1.0 Lsize=       1KiB time=00:00:00.00 bitrate=N/A speed=   0x elapsed=0:00:00.00    \n")]
    [InlineData("00:00:04.02", "frame=    0 fps=0.0 q=-1.0 Lsize=       1KiB time=00:00:00.00 bitrate=N/A speed=   0x elapsed=0:00:00.00    \n")]
    [InlineData("00:00:04.02", "size=       1kB time=N/A bitrate=N/A speed=N/A    \n")]
    public void FindShortfall_ReportsAnEmptyFile_HoweverShortTheSourceIs(string duration, string lastReport)
    {
        // Arrange
        var output = $"  Duration: {duration}, start: 0.000000, bitrate: N/A\n{lastReport}";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.NotNull(shortfall);
        Assert.Equal(TimeSpan.Parse(duration, CultureInfo.InvariantCulture), shortfall.Value.Expected);
        Assert.Equal(TimeSpan.Zero, shortfall.Value.Reached);
    }

    [Theory]
    [InlineData("size=       0kB time=N/A bitrate=N/A speed=N/A    \r")]
    [InlineData("size=       0kB time=-00:00:00.02 bitrate=  -0.0kbits/s speed=N/A    \r")]
    public void FindShortfall_ReturnsNull_WhenOnlyTheFirstReportIsEmpty(string firstReport)
    {
        // Arrange: at the start nothing has arrived yet
        var output = $"  Duration: 00:01:00.00, start: 0.000000, bitrate: 226 kb/s\n{firstReport}" +
                     "size=    1660kB time=00:00:59.97 bitrate= 226.5kbits/s speed= 564x    \n";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.Null(shortfall);
    }

    [Fact]
    public void FindShortfall_ReturnsNull_WhenAShortSourceIsComplete()
    {
        // Arrange
        var output = "  Duration: 00:00:04.02, start: 0.000000, bitrate: 389 kb/s\n" +
                     "frame=  100 fps=0.0 q=-1.0 Lsize=     190KiB time=00:00:04.00 bitrate= 388.5kbits/s speed=1.74e+03x elapsed=0:00:00.00    \n";

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.Null(shortfall);
    }

    [Theory]
    [InlineData("  Duration: N/A, start: 0.000000, bitrate: N/A\nsize= 1kB time=00:00:05.00 bitrate=1kbits/s\n")]
    [InlineData("  Duration: N/A, start: 0.000000, bitrate: N/A\nsize= 0kB time=N/A bitrate=N/A\n")]
    [InlineData("  Duration: 00:10:00.00, start: 0.000000\n")]
    [InlineData("  Duration: 00:10:00.00, start: 0.000000\nout_time=N/A\n")] // no progress report
    [InlineData("")]
    [InlineData(null)]
    public void FindShortfall_ReturnsNull_WhenLengthCannotBeJudged(string? output)
    {
        // Arrange
        // (output from the theory data)

        // Act
        var shortfall = FFmpegTransfer.FindShortfall(output);

        // Assert
        Assert.Null(shortfall);
    }

    [Theory]
    [InlineData("https://rodlzdf-a.akamaihd.net/video.mp4")]
    [InlineData("HTTP://example.org/playlist.m3u8")]
    public void ReconnectArguments_ResumesBrokenConnections_ForWebSources(string url)
    {
        // Arrange
        // (url from the theory data)

        // Act
        var args = FFmpegTransfer.ReconnectArguments(url);

        // Assert
        Assert.Equal(["-reconnect", "1", "-reconnect_on_network_error", "1", "-reconnect_delay_max", "30"], args);
        Assert.DoesNotContain("-reconnect_streamed", args);
    }

    [Fact]
    public void ReconnectArguments_ReturnsNothing_ForLocalFiles()
    {
        // Arrange
        var path = "/media/Filme/video.mkv";

        // Act
        var args = FFmpegTransfer.ReconnectArguments(path);

        // Assert
        Assert.Empty(args);
    }

    [Fact]
    public void WithWebInputOptions_AddsThemBeforeEveryWebInput_AndLeavesLocalInputsAlone()
    {
        // Arrange - a German video on disk and a language version from the broadcaster.
        string[] args = ["-i", "/media/Film.mkv", "-reconnect", "1", "-i", "https://example.org/en.mp4", "-map", "1:a", "-metadata:s:a:0", "source=https://example.org/en.mp4", "out.mkv"];

        // Act
        var result = FFmpegTransfer.WithWebInputOptions(args, probe: false, "Plugin/1 (Test)");

        // Assert
        Assert.Equal(
            ["-i", "/media/Film.mkv", "-reconnect", "1", "-rw_timeout", FFmpegTransfer.ReadTimeoutMicroseconds, "-user_agent", "Plugin/1 (Test)", "-i", "https://example.org/en.mp4", "-map", "1:a", "-metadata:s:a:0", "source=https://example.org/en.mp4", "out.mkv"],
            result);
    }

    [Fact]
    public void WithWebInputOptions_AddsThemBeforeAProbedUrl()
    {
        // Arrange - ffprobe takes its input without "-i".
        string[] args = ["-v", "error", "-show_entries", "format=duration", "-of", "json", "https://example.org/video.mp4"];

        // Act
        var result = FFmpegTransfer.WithWebInputOptions(args, probe: true, "Plugin/1 (Test)");

        // Assert
        Assert.Equal(["-v", "error", "-show_entries", "format=duration", "-of", "json", "-rw_timeout", FFmpegTransfer.ReadTimeoutMicroseconds, "-user_agent", "Plugin/1 (Test)", "https://example.org/video.mp4"], result);
    }

    [Theory]
    [InlineData("-rw_timeout", "5000000", "-user_agent", "Plugin/1 (Test)")]
    [InlineData("-user_agent", "Other/1", "-rw_timeout", FFmpegTransfer.ReadTimeoutMicroseconds)]
    public void WithWebInputOptions_KeepsAnOptionThatIsSetAlready(string name, string value, string addedName, string addedValue)
    {
        // Arrange
        string[] args = [name, value, "-i", "https://example.org/video.mp4", "out.mkv"];

        // Act
        var result = FFmpegTransfer.WithWebInputOptions(args, probe: false, "Plugin/1 (Test)");

        // Assert
        Assert.Equal([name, value, addedName, addedValue, "-i", "https://example.org/video.mp4", "out.mkv"], result);
    }
}
