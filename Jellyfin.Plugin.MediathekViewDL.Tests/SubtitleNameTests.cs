using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediaBrowser.Controller.Library;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Jellyfin only takes a subtitle for a video if its name begins with that of the video.
/// </summary>
public class SubtitleNameTests
{
    [Theory]
    [InlineData(FileType.Video, true, SubtitleKind.Full, "Film.mkv", "Film.fra.vtt")]
    [InlineData(FileType.Video, true, SubtitleKind.Forced, "Film.mkv", "Film.fra.forced.vtt")]
    [InlineData(FileType.Video, true, SubtitleKind.HearingImpaired, "Film.mkv", "Film.fra.sdh.vtt")]
    [InlineData(FileType.Video, false, SubtitleKind.Full, "Film.nor.mkv", "Film.nor.fra.vtt")]
    [InlineData(FileType.Strm, false, SubtitleKind.Full, "Film.nor.strm", "Film.nor.fra.vtt")]
    [InlineData(FileType.Audio, false, SubtitleKind.Full, "Film.nor.mka", "Film.fra.vtt")] // a soundtrack belongs to the main video
    public void GetSubtitlePath_ShouldBeginWithTheNameOfTheVideo(FileType type, bool isMainVideo, SubtitleKind kind, string expectedMainFile, string expected)
    {
        // Arrange
        var configuration = new PluginConfiguration { Paths = { DefaultSubscriptionMoviePath = "/filme" } };
        var service = new FileNameBuilderService(
            Mock.Of<ILogger<FileNameBuilderService>>(),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            Mock.Of<ILibraryManager>());
        var plan = new DownloadPlan
        {
            Kind = PlanKind.Movie,
            SeriesName = "Film",
            Title = "Film",
            ShownTitle = "Film",
            FileTitle = "Film",
            Language = "nor",
            IsMainVideo = isMainVideo,
            FileType = type,
        };
        var paths = service.GenerateDownloadPaths(plan, DownloadContext.Subscription);

        // Act
        var path = service.GetSubtitlePath(plan, paths, new SubtitleUrlDto { Url = "https://arte.tv/a.vtt", Type = SubtitleType.WEBVTT, Language = "fra", Kind = kind });

        // Assert
        Assert.Equal((expectedMainFile, expected), (Path.GetFileName(paths.MainFilePath), Path.GetFileName(path)));
    }
}
