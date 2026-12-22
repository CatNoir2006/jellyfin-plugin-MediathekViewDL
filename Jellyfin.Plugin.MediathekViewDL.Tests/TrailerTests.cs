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
/// MDR numbers the trailer like the episode: "Trailer zur Folge 1159: Kleine Risse (S29/E29)".
/// </summary>
public sealed class TrailerTests : IDisposable
{
    private const string Episode = "Staffel 29/S29E29 - Kleine Risse.mkv";

    private readonly DirectoryInfo _library = Directory.CreateTempSubdirectory("trailers");
    private readonly SubscriptionProcessor _processor;

    public TrailerTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());

        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto
            {
                QueryInfo = new QueryInfoDto { TotalResults = 2 },
                Groups = [ResultGroupDto.FromSingleVersion(CreateItem("1", "Trailer zur Folge 1159: Kleine Risse (S29/E29)")), ResultGroupDto.FromSingleVersion(CreateItem("2", "Folge 1159: Kleine Risse (S29/E29)"))],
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

    public static TheoryData<SeriesSettings, string[]> Settings => new()
    {
        { new SeriesSettings(), ["Trailer zur Folge 1159_ Kleine Risse/Trailer zur Folge 1159_ Kleine Risse.mkv", Episode] },
        { new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveTrailers = true }, ["Staffel 29/trailers/Trailer zur Folge 1159_ Kleine Risse.mkv", Episode] },
        { new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveTrailers = false }, [Episode] },
        { new SeriesSettings { EnforceSeriesParsing = true }, [Episode] },
    };

    public void Dispose() => _library.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task GetJobsForSubscriptionAsync_ShouldTreatANumberedTrailerLikeAnyOther(SeriesSettings settings, string[] expectedFiles)
    {
        // Act
        var files = await GetFilesAsync(settings, enhancedDuplicateDetection: false);

        // Assert
        Assert.Equal(expectedFiles, files);
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task GetJobsForSubscriptionAsync_ShouldTreatATrailerAsTrailer_WithDateAndTimeInTheTitle(SeriesSettings settings, string[] expectedFiles)
    {
        // Arrange
        MetadataSettings[] metadata =
        [
            new() { AppendDateToTitle = true },
            new() { AppendTimeToTitle = true },
            new() { AppendDateToTitle = true, AppendTimeToTitle = true },
        ];
        string[] suffixes = [" - 2026-12-17", " - 21-00", " - 2026-12-17 21-00"];

        foreach (var (setting, suffix) in metadata.Zip(suffixes))
        {
            // Act
            var files = await GetFilesAsync(settings, enhancedDuplicateDetection: false, setting);

            // Assert
            Assert.Equal(expectedFiles.Select(file => file.Replace("Kleine Risse", "Kleine Risse" + suffix, StringComparison.Ordinal)), files);
        }
    }

    [Theory]
    [InlineData("Staffel 29/S29E29 - Trailer zur _ Kleine Risse.mkv")] // its name in older versions
    [InlineData("Staffel 29/trailers/Trailer zur Folge 1159_ Kleine Risse.mkv")]
    [InlineData("Folge 1159 - Trailer.deu.strm")]
    public async Task GetJobsForSubscriptionAsync_ShouldDownloadTheEpisode_WhenOnlyItsTrailerExists(string trailer)
    {
        // Arrange
        var path = Path.Combine(_library.FullName, trailer);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty);

        // Act
        var files = await GetFilesAsync(new SeriesSettings { EnforceSeriesParsing = true }, enhancedDuplicateDetection: true);

        // Assert
        Assert.Equal([Episode], files);
    }

    private async Task<List<string>> GetFilesAsync(SeriesSettings settings, bool enhancedDuplicateDetection, MetadataSettings? metadata = null)
    {
        var subscription = new Subscription
        {
            Name = "In aller Freundschaft",
            Download = new DownloadSettings { DownloadPath = _library.FullName, EnhancedDuplicateDetection = enhancedDuplicateDetection },
            Series = settings,
            Metadata = metadata ?? new MetadataSettings(),
        };
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);
        return jobs
            .Select(job => Path.GetRelativePath(_library.FullName, Assert.Single(job.DownloadItems).DestinationPath).Replace('\\', '/'))
            .ToList();
    }

    private static ResultItemDto CreateItem(string id, string title) => new()
    {
        Id = id,
        Channel = "MDR",
        Topic = "In aller Freundschaft",
        Title = title,
        Description = string.Empty,
        WebsiteUrl = string.Empty,
        Timestamp = new DateTimeOffset(2026, 12, 17, 20, 0, 0, TimeSpan.Zero),
        VideoUrls = [new VideoUrlDto { Url = $"https://mdr.de/{id}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
