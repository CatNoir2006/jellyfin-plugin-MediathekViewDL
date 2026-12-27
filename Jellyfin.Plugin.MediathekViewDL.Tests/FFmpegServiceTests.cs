using System.Text;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;
using Moq;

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
    [InlineData("deu", new[] { "-metadata:s:a:0", "language=deu" })]
    [InlineData("fra", new[] { "-metadata:s:a:0", "language=fra" })]
    [InlineData("und", new string[0])] // then the broadcaster may know more
    [InlineData(null, new string[0])]
    public void CreateDownloadArguments_ShouldCorrectTheLanguage(string? language, string[] expected)
    {
        // Arrange: files of SR, ARD-alpha and funk say "eng" for German sound
        const string Url = "https://example.org/video.mp4";
        var metadata = new MediaMetadata { Id = "1", Language = language };

        // Act
        var args = FFmpegService.CreateDownloadArguments(Url, "/tmp/video.mkv", 0, metadata);

        // Assert
        Assert.Equal(
            [.. FFmpegTransfer.ReconnectArguments(Url), "-i", Url, "-metadata", $"{MediaMetadataKeys.MetadataKey}={MediaMetadataKeys.Serialize(metadata)}", .. expected, "-disposition:a:0", "+default", "-sn", "-c", "copy", "-f", "matroska", "-y", "/tmp/video.mkv"],
            args);
    }

    [Fact]
    public void CreateAudioArguments_ShouldNoteWhereTheSoundIsFrom()
    {
        // Arrange
        var metadata = new MediaMetadata { Id = "1", Language = "nor", WebsiteUrl = "https://www.arte.tv/de/videos/129848-012-A/beforeigners/" };

        // Act
        var args = FFmpegService.CreateAudioArguments("https://example.org/a.mp4", "/tmp/ton.mka", "nor", true, false, null, metadata);

        // Assert
        Assert.Contains($"{MediaMetadataKeys.MetadataKey}={MediaMetadataKeys.Serialize(metadata)}", args);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1.5, "1.5")]
    public void Arguments_ShouldLimitTheSpeed_OfVideosAndSoundtracks(double readRate, string? expected)
    {
        // Act
        var video = FFmpegService.CreateDownloadArguments("https://example.org/a.mp4", "/tmp/a.mkv", readRate, null);
        var sound = FFmpegService.CreateAudioArguments("https://example.org/a.mp4", "/tmp/a.mka", "fra", false, false, null, null, readRate);

        // Assert: before the source it is for
        Assert.All([video, sound], args => Assert.Equal(expected, args.SkipWhile(arg => arg != "-readrate").TakeWhile(arg => arg != "-i").ElementAtOrDefault(1)));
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
        var args = FFmpegService.CreateAudioArguments(Url, "/tmp/ton.mka", "fra", isOriginal, isAudioDescription, title, null);

        // Assert
        Assert.Equal(
            [.. FFmpegTransfer.ReconnectArguments(Url), "-i", Url, "-vn", "-sn", "-acodec", "copy", "-metadata:s:a:0", "language=fra", .. expected, "-f", "matroska", "-y", "/tmp/ton.mka"],
            args);
    }

    [Fact]
    public async Task ExtractAudioFromWebAsync_ShouldPassOnWhatIsNotedInTheFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // no shell script there
        }

        // Arrange: a script in place of ffmpeg, which only writes down how it was called
        var folder = Directory.CreateTempSubdirectory("ffmpeg");
        try
        {
            var script = Path.Combine(folder.FullName, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$0.args\"\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var service = new FFmpegService(
                Mock.Of<ILogger<FFmpegService>>(),
                Mock.Of<IMediaEncoder>(encoder => encoder.EncoderPath == script),
                Mock.Of<IUrlValidationService>(urls => urls.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) == Task.FromResult(true)),
                Mock.Of<IConfigurationProvider>());

            // Act
            var success = await service.ExtractAudioFromWebAsync("https://ard.de/film.mp4", "/tmp/ton.mka", "fra", false, false, null, new MediaMetadata { Id = "abc", Language = "fra" }, new Progress<double>(), CancellationToken.None);

            // Assert
            Assert.True(success);
            Assert.Contains("MediathekViewDL={\"id\":\"abc\"", await File.ReadAllTextAsync($"{script}.args"), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
