using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.MediaEncoding;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// The playlists of arte have 432p, 1080p and 720p, in this order, each as H.264 and as HEVC.
/// </summary>
public sealed class PlaylistResolutionTests : IDisposable
{
    private const string Url = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/eb59815a/VA/XQ+KS+CHEV1/136713-000-A.m3u8";

    // What ffprobe answers, shortened.
    private const string Probed = """
        {"streams":[
        {"index":0,"codec_name":"h264","codec_type":"video","width":768,"height":432,"disposition":{"default":1}},
        {"index":1,"codec_name":"h264","codec_type":"video","width":1920,"height":1080,"disposition":{"default":1}},
        {"index":2,"codec_name":"h264","codec_type":"video","width":1280,"height":720,"disposition":{"default":1}},
        {"index":3,"codec_name":"hevc","codec_type":"video","width":768,"height":432,"disposition":{"default":1}},
        {"index":4,"codec_name":"hevc","codec_type":"video","width":1920,"height":1080,"disposition":{"default":1}},
        {"index":5,"codec_name":"hevc","codec_type":"video","width":1280,"height":720,"disposition":{"default":1}},
        {"index":6,"codec_name":"aac","codec_type":"audio","channels":2,"disposition":{"default":0}},
        {"index":7,"codec_name":"aac","codec_type":"audio","channels":2,"disposition":{"default":1}},
        {"index":8,"codec_name":"webvtt","codec_type":"subtitle","disposition":{"default":0}}],
        "format":{"duration":"115.680000"}}
        """;

    private static readonly VideoTrack[] _tracks = [new(0, 432, "h264"), new(1, 1080, "h264"), new(2, 720, "h264"), new(3, 432, "hevc"), new(4, 1080, "hevc"), new(5, 720, "hevc")];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("resolution");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData(null, null, QualitySelectionOrder.HighestToLowest, 1)]
    [InlineData(null, 720, QualitySelectionOrder.HighestToLowest, 2)]
    [InlineData(null, 1000, QualitySelectionOrder.HighestToLowest, 2)]
    [InlineData(null, 480, QualitySelectionOrder.HighestToLowest, 0)]
    [InlineData(720, null, QualitySelectionOrder.LowestToHighest, 2)]
    [InlineData(null, null, QualitySelectionOrder.LowestToHighest, 0)]
    [InlineData(500, 700, QualitySelectionOrder.LowestToHighest, 0)] // nothing fits: never above the limit
    [InlineData(null, 240, QualitySelectionOrder.HighestToLowest, 0)]
    public void Choose_ShouldTakeWhatFitsTheSettings(int? min, int? max, QualitySelectionOrder order, int expected)
    {
        // Act: HEVC first must not matter
        var chosen = VideoTrack.Choose(_tracks.Reverse().ToList(), new BaseDownloadSettings { MinHeight = min, MaxHeight = max, SelectionOrder = order });

        // Assert
        Assert.Equal(expected, chosen?.Index);
    }

    [Theory]
    [InlineData(null, null, new[] { "-i", Url, "-disposition:a:0" })] // ffmpeg takes the best by itself
    [InlineData(null, 720, new[] { "-i", Url, "-map", "0:2", "-map", "0:7", "-disposition:a:0" })]
    [InlineData(null, 480, new[] { "-i", Url, "-map", "0:0", "-map", "0:7", "-disposition:a:0" })]
    public async Task DownloadFileAsync_ShouldOnlyLoadTheResolutionTheSettingsWant(int? min, int? max, string[] expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return; // no shell script there
        }

        // Arrange
        var service = CreateService();

        // Act
        var success = await service.DownloadFileAsync(Url, "/tmp/video.mkv", 0, new Progress<double>(), CancellationToken.None, null, new BaseDownloadSettings { MinHeight = min, MaxHeight = max });

        // Assert
        var args = await File.ReadAllLinesAsync(Path.Combine(_folder.FullName, "ffmpeg.args"));
        Assert.True(success);
        Assert.Equal(expected, args.SkipWhile(arg => arg != "-i").Take(expected.Length));
    }

    [Theory]
    [InlineData(720, null, true)]
    [InlineData(1080, null, true)]
    [InlineData(null, 480, true)]
    [InlineData(null, 720, true)]
    [InlineData(1440, null, false)]
    [InlineData(null, 240, false)]
    [InlineData(500, 700, false)]
    public async Task GetOrderedCandidatesAsync_ShouldLookAtAllResolutions_WhenItMeasures(int? min, int? max, bool isFound)
    {
        if (OperatingSystem.IsWindows())
        {
            return; // no shell script there
        }

        // Arrange
        var selector = new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), CreateService());
        var settings = new BaseDownloadSettings { MinHeight = min, MaxHeight = max, SkipVideoQualityProbing = false };

        // Act
        var candidates = await selector.GetOrderedCandidatesAsync([new VideoUrlDto { Url = Url, Quality = 2 }], settings, CancellationToken.None);

        // Assert
        Assert.Equal(isFound, candidates.Count == 1);
    }

    private FFmpegService CreateService()
    {
        // Scripts in place of ffprobe and ffmpeg: one answers for the playlist, the other only writes down how it was called.
        File.WriteAllText(Path.Combine(_folder.FullName, "answer.json"), Probed);
        var (probe, ffmpeg) = (CreateScript("ffprobe", "cat \"$(dirname \"$0\")/answer.json\""), CreateScript("ffmpeg", "printf '%s\\n' \"$@\" > \"$0.args\""));
        return new FFmpegService(
            Mock.Of<ILogger<FFmpegService>>(),
            Mock.Of<IMediaEncoder>(encoder => encoder.EncoderPath == ffmpeg && encoder.ProbePath == probe),
            Mock.Of<IUrlValidationService>(urls => urls.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) == Task.FromResult(true)),
            Mock.Of<IConfigurationProvider>());
    }

    private string CreateScript(string name, string command)
    {
        var path = Path.Combine(_folder.FullName, name);
        File.WriteAllText(path, $"#!/bin/sh\n{command}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }
}
