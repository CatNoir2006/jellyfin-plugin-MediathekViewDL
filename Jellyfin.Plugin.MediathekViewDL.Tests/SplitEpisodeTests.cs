using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// ZDF shows some episodes in two halves: "Der Weg zurück (1)" and "Der Weg zurück (2)", both as S16/E08.
/// </summary>
public sealed class SplitEpisodeTests : IDisposable
{
    private const string Part1 = "S16E08 - Der Weg zurück - part1.mkv";
    private const string Part2 = "S16E08 - Der Weg zurück - part2.mkv";

    private readonly DirectoryInfo _library = Directory.CreateTempSubdirectory("split-episodes");
    private readonly Subscription _subscription;
    private readonly SubscriptionProcessor _processor;

    public SplitEpisodeTests()
    {
        _subscription = new Subscription
        {
            Name = "Der Bergdoktor",
            Download = new DownloadSettings { DownloadPath = _library.FullName, EnhancedDuplicateDetection = true },
        };

        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());

        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto
            {
                QueryInfo = new QueryInfoDto { TotalResults = 2 },
                Groups = [ResultGroupDto.FromSingleVersion(CreateItem("1", "Der Weg zurück (1) (S16/E08)")), ResultGroupDto.FromSingleVersion(CreateItem("2", "Der Weg zurück (2) (S16/E08)"))],
            });

        var videoParser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        _processor = new SubscriptionProcessor(
            Mock.Of<ILogger<SubscriptionProcessor>>(),
            apiClientMock.Object,
            EnrichmentTestHelper.CreateService(videoParser),
            EnrichmentTestHelper.CreateMerger(),
            new LocalMediaScanner(Mock.Of<ILogger<LocalMediaScanner>>(), videoParser),
            new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>()),
            Mock.Of<IFFmpegService>(),
            Mock.Of<IDownloadHistoryRepository>(),
            configurationMock.Object,
            Mock.Of<IDownloadQueueManager>(),
            new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), Mock.Of<IFFmpegService>()));
    }

    public void Dispose() => _library.Delete(recursive: true);

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldDownloadBothParts_ForJellyfinToPlayAsOneEpisode()
    {
        // Arrange
        var namingOptions = new NamingOptions();
        var resolver = new VideoListResolver(namingOptions);

        // Act
        var paths = await GetVideoPathsAsync();
        var files = paths.Select(path => VideoResolver.Resolve(path, false, namingOptions)!).ToList();
        var episodes = resolver.Resolve(files, collectionType: CollectionType.tvshows);

        // Assert: one episode of two files, not one episode in two versions.
        Assert.Equal([Part1, Part2], paths.Select(Path.GetFileName));
        var episode = Assert.Single(episodes);
        Assert.Equal(paths, episode.Files.Select(file => file.Path));
        Assert.Empty(episode.AlternateVersions);
    }

    [Theory]
    [InlineData("S16E08 - Der Weg zurück - part2.mkv")]
    [InlineData("S16E08 - Der Weg zurück - part2 [AD].deu.mka")]
    [InlineData("S16E08 - Der Weg zurück - part2.eng.mka")]
    public async Task GetJobsForSubscriptionAsync_ShouldNotSkipAPart_WhenOnlyTheOtherOneExists(string otherPart)
    {
        // Arrange
        await CreateFileAsync(otherPart);

        // Act
        var paths = await GetVideoPathsAsync();

        // Assert
        Assert.Contains(Part1, paths.Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(Part1, Part2)]
    [InlineData("S16E08 - Der Weg zurück.mkv")] // may be the whole episode
    public async Task GetJobsForSubscriptionAsync_ShouldSkipPartsThatExist(params string[] existingFiles)
    {
        // Arrange
        foreach (var file in existingFiles)
        {
            await CreateFileAsync(file);
        }

        // Act
        var paths = await GetVideoPathsAsync();

        // Assert
        Assert.Empty(paths);
    }

    private Task CreateFileAsync(string name) => File.WriteAllTextAsync(Path.Combine(_library.FullName, name), string.Empty);

    private async Task<List<string>> GetVideoPathsAsync()
    {
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);
        return jobs.Select(job => Assert.Single(job.DownloadItems).DestinationPath).ToList();
    }

    private static ResultItemDto CreateItem(string id, string title) => new()
    {
        Id = id,
        Channel = "ZDF",
        Topic = "Der Bergdoktor",
        Title = title,
        Description = string.Empty,
        WebsiteUrl = string.Empty,
        VideoUrls = [new VideoUrlDto { Url = $"https://zdf.de/{id}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
