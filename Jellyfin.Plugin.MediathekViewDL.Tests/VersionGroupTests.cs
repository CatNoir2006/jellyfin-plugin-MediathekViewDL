using Jellyfin.Plugin.MediathekViewDL.Api.Controller;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Library;
using MediathekView.Api;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Groups with several versions. MediathekView does not deliver them yet (#241).
/// </summary>
public class VersionGroupTests
{
    private readonly Mock<IMediathekViewApiClient> _apiClientMock = new();
    private readonly Mock<IConfigurationProvider> _configurationMock = new();

    private readonly ResultGroupDto _group = new()
    {
        GroupId = "group",
        SeasonNumber = 2,
        EpisodeNumber = 5,
        Type = ResultGroupType.Episode,
        Tags = ["Krimi"],
        Versions = [CreateVersion("1", "Zerrissen (S02/E05)", 100), CreateVersion("2", "Zerrissen (S02/E05) (Audiodeskription)", 200)],
    };

    public VersionGroupTests()
    {
        _configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());
        _apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = 1 }, Groups = [_group] });
    }

    [Fact]
    public void Apply_ShouldKeepTheGroup_WhenOnlyOneVersionIsExcluded()
    {
        // Arrange
        var query = new ApiQueryDto { Queries = [new QueryFieldsDto { Query = "Audiodeskription", Fields = [QueryFieldType.Title], IsExclude = true }] };

        // Act
        var result = LocalSearchFilter.Apply([_group], query);

        // Assert
        var group = Assert.Single(result);
        Assert.Equal("1", Assert.Single(group.Versions).Id);
        Assert.Equal(_group with { Versions = group.Versions }, group);
    }

    [Fact]
    public void Apply_ShouldLeaveOutTheGroup_WhenNoVersionIsLeft()
    {
        // Arrange
        var query = new ApiQueryDto { MinBroadcastDate = DateTimeOffset.FromUnixTimeSeconds(201) };

        // Act
        var result = LocalSearchFilter.Apply([_group], query);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldProcessEveryVersion()
    {
        // Arrange
        var processor = CreateProcessor();
        var subscription = new Subscription
        {
            Name = "Tatort",
            Download = new DownloadSettings { DownloadPath = "/abo" },
            Accessibility = new AccessibilitySettings { AllowAudioDescription = true },
        };

        // Act
        var jobs = await processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(["1", "2"], jobs.Select(job => job.ItemId));
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldNameTheSeriesAfterTheSubscription()
    {
        // Arrange: the topic is "Tatort"
        var processor = CreateProcessor();
        var subscription = new Subscription { Name = "Tatort Kiel", Download = new DownloadSettings { DownloadPath = "/abo" } };

        // Act
        var jobs = await processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal("Tatort Kiel", Assert.Single(jobs).ItemInfo.Topic);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldMergeAGroupThatIsSpreadOverSeveralResults()
    {
        // Arrange: only the first part of the group names season and episode
        ResultGroupDto[] parts =
        [
            new() { GroupId = "group", Versions = [CreateVersion("1", "Zerrissen (S02/E05)", 100)] },
            new() { GroupId = "group", Versions = [CreateVersion("2", "Zerrissen (Englisch)", 100)] },
        ];
        _apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = 2 }, Groups = parts });
        var processor = CreateProcessor();
        var subscription = new Subscription { Name = "Tatort", Download = new DownloadSettings { DownloadPath = "/abo" } };

        // Act
        var jobs = await processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal([("1", 2, 5, "deu"), ("2", 2, 5, "eng")], jobs.Select(job => (job.ItemId, job.ItemInfo.SeasonNumber ?? 0, job.ItemInfo.EpisodeNumber ?? 0, job.ItemInfo.Language)));
    }

    [Theory]
    [InlineData("Trailer: Zerrissen (S02/E05)", false)]
    [InlineData("Trailer: Zerrissen (S02/E05)", true)]
    [InlineData("Interview zu Zerrissen", false)]
    [InlineData("Interview zu Zerrissen", true)]
    [InlineData("Zerrissen (2) (S02/E05)", false)]
    [InlineData("Zerrissen (2) (S02/E05)", true)]
    public async Task GetJobsForSubscriptionAsync_ShouldKeepOtherVideosOfTheGroupApart(string otherTitle, bool isListedFirst)
    {
        // Arrange: once as two results, once as two versions of one result
        var episode = CreateVersion("episode", "Zerrissen (1) (S02/E05)", 100);
        var other = CreateVersion("other", otherTitle, 100);
        ResultItemDto[] entries = isListedFirst ? [other, episode] : [episode, other];
        ResultGroupDto[][] answers =
        [
            entries.Select(entry => new ResultGroupDto { GroupId = "group", Versions = [entry] }).ToArray(),
            [new ResultGroupDto { GroupId = "group", Versions = entries }],
        ];
        var expected = await Task.WhenAll(new[] { episode, other }.Select(entry => DescribeAsync([ResultGroupDto.FromSingleVersion(entry)])));

        foreach (var answer in answers)
        {
            // Act
            var described = await DescribeAsync(answer);

            // Assert: the same as if MediathekView had not grouped them
            Assert.Equal(expected.SelectMany(infos => infos).OrderBy(info => info), described.OrderBy(info => info));
        }
    }

    private async Task<List<string>> DescribeAsync(ResultGroupDto[] answer)
    {
        _apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = answer.Length }, Groups = answer });
        var subscription = new Subscription { Name = "Tatort", Download = new DownloadSettings { DownloadPath = "/abo" } };
        var jobs = await CreateProcessor().GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);
        return jobs.Select(job => $"{job.ItemId}: {job.ItemInfo}, {job.DownloadItems.First().DestinationPath}").ToList();
    }

    [Fact]
    public async Task Search_ShouldListEveryVersion()
    {
        // Arrange
        var controller = new SearchController(_apiClientMock.Object, _configurationMock.Object, new QueryParser(), Mock.Of<ILogger<SearchController>>());

        // Act
        var response = await controller.Search("Zerrissen", null, null, null, null, null, null, null, CancellationToken.None);

        // Assert
        var versions = Assert.IsAssignableFrom<IEnumerable<ResultItemDto>>(Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.Equal(_group.Versions, versions);
    }

    private SubscriptionProcessor CreateProcessor()
    {
        var videoParser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        return new SubscriptionProcessor(
            Mock.Of<ILogger<SubscriptionProcessor>>(),
            _apiClientMock.Object,
            EnrichmentTestHelper.CreateService(videoParser),
            EnrichmentTestHelper.CreateMerger(),
            new LocalMediaScanner(Mock.Of<ILogger<LocalMediaScanner>>(), videoParser),
            new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), _configurationMock.Object, Mock.Of<ILibraryManager>()),
            Mock.Of<IFFmpegService>(),
            Mock.Of<IDownloadHistoryRepository>(),
            _configurationMock.Object,
            Mock.Of<IDownloadQueueManager>(),
            new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), Mock.Of<IFFmpegService>()));
    }

    private static ResultItemDto CreateVersion(string id, string title, long timestamp) => new()
    {
        Id = id,
        Channel = "ARD",
        Topic = "Tatort",
        Title = title,
        Description = string.Empty,
        Timestamp = DateTimeOffset.FromUnixTimeSeconds(timestamp),
        VideoUrls = [new VideoUrlDto { Url = $"https://example.org/{id}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
