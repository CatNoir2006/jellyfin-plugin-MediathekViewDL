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
/// Series whose episodes have no title of their own, in a subscription named exactly like the series:
/// "Beforeigners - Mörderische Zeiten - (1/6)".
/// </summary>
public class SeriesNameAsTitleTests
{
    private readonly Mock<IMediathekViewApiClient> _apiClientMock = new();
    private readonly SubscriptionProcessor _processor;

    public SeriesNameAsTitleTests()
    {
        var configuration = new PluginConfiguration
        {
            Paths = { DefaultSubscriptionShowPath = "/shows", DefaultSubscriptionMoviePath = "/movies" },
        };
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(configuration);
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(configuration);

        _processor = new SubscriptionProcessor(
            Mock.Of<ILogger<SubscriptionProcessor>>(),
            _apiClientMock.Object,
            EnrichmentTestHelper.CreateService(new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService())),
            EnrichmentTestHelper.CreateMerger(),
            Mock.Of<ILocalMediaScanner>(),
            new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>()),
            Mock.Of<IFFmpegService>(),
            Mock.Of<IDownloadHistoryRepository>(),
            configurationMock.Object,
            Mock.Of<IDownloadQueueManager>(),
            new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), Mock.Of<IFFmpegService>()));
    }

    [Theory]
    [InlineData("Beforeigners - Mörderische Zeiten", "S01E01 - Beforeigners - Mörderische Zeiten.mkv")]
    [InlineData("beforeigners - mörderische zeiten", "S01E01 - Beforeigners - Mörderische Zeiten.mkv")]
    [InlineData("Beforeigners", "S01E01 - Mörderische Zeiten.mkv")]
    [InlineData("Meine Serien", "S01E01 - Beforeigners - Mörderische Zeiten.mkv")]
    public async Task GetJobsForSubscriptionAsync_ShouldAlwaysHaveATitle_ForArteSeries(string subscriptionName, string expectedFile)
    {
        // Arrange
        SetItem("Beforeigners - Mörderische Zeiten - Staffel 1 (1/6)", "https://www.arte.tv/de/videos/129848-001-A/beforeigners-moerderische-zeiten-staffel-1-1-6/");

        // Act
        var path = await GetPathAsync(new Subscription { Name = subscriptionName });

        // Assert
        Assert.Equal($"/shows/{subscriptionName}/Staffel 1/{expectedFile}", path);
    }

    [Theory]
    [InlineData("Teamgeist - Unser Weg", "Teamgeist - Unser Weg (6/8)", "/movies/Teamgeist - Unser Weg (6_8)/Teamgeist - Unser Weg (6_8).mkv")] // ORF
    [InlineData("Das Geheimnis der Bibel", "Das Geheimnis der Bibel (2/2)", "/movies/Das Geheimnis der Bibel (2_2)/Das Geheimnis der Bibel (2_2).mkv")] // 3sat
    [InlineData("Zur Sache Rheinland-Pfalz", "Zur Sache Rheinland-Pfalz!", "/movies/Zur Sache Rheinland-Pfalz!/Zur Sache Rheinland-Pfalz!.mkv")] // SWR
    public async Task GetJobsForSubscriptionAsync_ShouldNotNameAFileAfterACounterOnly_ForOtherChannels(string name, string title, string expectedPath)
    {
        // Arrange
        SetItem(title, string.Empty);

        // Act
        var path = await GetPathAsync(new Subscription { Name = name });

        // Assert
        Assert.Equal(expectedPath, path);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldNotSaveProgrammesOfTheSameDayToOneFile()
    {
        // Arrange
        string[] programmes = ["MDR um 2", "MDR SACHSENSPIEGEL", "Riverboat"];
        var paths = new List<string>();

        // Act
        foreach (var name in programmes)
        {
            SetItem($"{name} vom 11. Dezember", string.Empty);
            paths.Add(await GetPathAsync(new Subscription { Name = name }));
        }

        // Assert
        Assert.Equal(programmes.Select(name => $"/movies/{name} vom 11. Dezember/{name} vom 11. Dezember.mkv"), paths);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldPutTheDateBehindTheTitle_WhenTheTitleIsTheSeriesName()
    {
        // Arrange
        SetItem("Beforeigners - Mörderische Zeiten - (1/6)", "https://www.arte.tv/de/videos/129849-001-A/beforeigners-moerderische-zeiten-staffel-2-1-6/");
        var subscription = new Subscription
        {
            Name = "Beforeigners - Mörderische Zeiten",
            Metadata = new MetadataSettings { AppendDateToTitle = true },
        };

        // Act
        var path = await GetPathAsync(subscription);

        // Assert
        Assert.EndsWith("/S02E01 - Beforeigners - Mörderische Zeiten - 2026-01-15.mkv", path, StringComparison.Ordinal);
    }

    private void SetItem(string title, string websiteUrl) => _apiClientMock
        .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new QueryResultDto
        {
            QueryInfo = new QueryInfoDto { TotalResults = 1 },
            Groups =
            [
                ResultGroupDto.FromSingleVersion(new ResultItemDto
                {
                    Id = "1",
                    Channel = "ARTE.DE",
                    Topic = "Fernsehfilme und Serien - Serien",
                    Title = title,
                    Description = string.Empty,
                    WebsiteUrl = websiteUrl,
                    Timestamp = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero),
                    VideoUrls = [new VideoUrlDto { Url = "https://example.org/video.mp4", Quality = 3 }],
                    SubtitleUrls = [],
                    ExternalIds = [],
                }),
            ],
        });

    private async Task<string> GetPathAsync(Subscription subscription)
    {
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);
        return Assert.Single(Assert.Single(jobs).DownloadItems).DestinationPath.Replace('\\', '/');
    }
}
