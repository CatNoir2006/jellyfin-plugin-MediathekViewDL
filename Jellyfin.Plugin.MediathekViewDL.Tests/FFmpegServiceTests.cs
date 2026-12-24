using System.Text;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class FFmpegServiceTests
{
    [Fact]
    public void CreateStartInfo_ShouldReadTheOutputAsUtf8()
    {
        // Act
        var startInfo = FFmpegService.CreateStartInfo("ffprobe", ["-i", "Tödliche Grüße.mkv"]);

        // Assert: elsewhere it is the default, but Windows would take the code page of the console
        Assert.Equal((Encoding.UTF8, Encoding.UTF8), (startInfo.StandardOutputEncoding, startInfo.StandardErrorEncoding));
        Assert.Equal(("ffprobe", true, true, false), (startInfo.FileName, startInfo.RedirectStandardOutput, startInfo.RedirectStandardError, startInfo.UseShellExecute));
        Assert.Equal(["-i", "Tödliche Grüße.mkv"], startInfo.ArgumentList);
    }

    [Theory]
    [InlineData("https://manifest-arte.akamaized.net/129848-012-A.m3u8")]
    [InlineData("https://example.org/PLAYLIST.M3U8")]
    public void CreateDownloadArguments_ShouldLeaveOutTheSubtitlesOfAPlaylist(string url)
    {
        // Arrange
        var metadata = new MediaMetadata { Id = "1", Title = "Mörderische Zeiten" };

        // Act
        var args = FFmpegService.CreateDownloadArguments(url, "/tmp/video.mkv", 1, metadata);

        // Assert
        Assert.Equal(
            [
                "-protocol_whitelist", "file,http,https,tcp,tls", "-readrate", "1", .. FFmpegTransfer.ReconnectArguments(url), "-i", url,
                "-metadata", $"{MediaMetadataKeys.MetadataKey}={MediaMetadataKeys.Serialize(metadata)}", "-disposition:a:0", "+default", "-sn", "-c", "copy", "-f", "matroska", "-y", "/tmp/video.mkv",
            ],
            args);
    }

    [Fact]
    public void CreateDownloadArguments_ShouldOnlySetWhatIsNeeded()
    {
        // Arrange
        const string Url = "https://rodlzdf-a.akamaihd.net/video.mp4";

        // Act
        var args = FFmpegService.CreateDownloadArguments(Url, "/tmp/video.mkv", 0, null);

        // Assert
        Assert.Equal([.. FFmpegTransfer.ReconnectArguments(Url), "-i", Url, "-disposition:a:0", "+default", "-sn", "-c", "copy", "-f", "matroska", "-y", "/tmp/video.mkv"], args);
    }

    [Theory]
    [InlineData(true, false, null, new[] { "-disposition:a:0", "original" })]
    [InlineData(false, true, null, new[] { "-disposition:a:0", "visual_impaired" })]
    [InlineData(true, true, "Hörfassung", new[] { "-metadata:s:a:0", "title=Hörfassung", "-disposition:a:0", "original+visual_impaired" })]
    [InlineData(false, false, "", new[] { "-disposition:a:0", "0" })]
    public void CreateAudioArguments_ShouldOnlyKeepTheSound(bool isOriginal, bool isAudioDescription, string? title, string[] expected)
    {
        // Arrange
        const string Url = "https://manifest-arte.akamaized.net/129848-012-A.m3u8";

        // Act
        var args = FFmpegService.CreateAudioArguments(Url, "/tmp/ton.mka", "fra", isOriginal, isAudioDescription, title);

        // Assert
        Assert.Equal(
            [.. FFmpegTransfer.ReconnectArguments(Url), "-i", Url, "-vn", "-sn", "-acodec", "copy", "-metadata:s:a:0", "language=fra", .. expected, "-f", "matroska", "-y", "/tmp/ton.mka"],
            args);
    }
}
