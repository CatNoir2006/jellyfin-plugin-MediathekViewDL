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
/// The setting to append the date makes an episode of everything without a number, but not of an interview.
/// </summary>
public class InterviewTests
{
    private readonly Mock<IMediathekViewApiClient> _apiClientMock = new();
    private readonly SubscriptionProcessor _processor;

    public InterviewTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());

        var videoParser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        _processor = new SubscriptionProcessor(
            Mock.Of<ILogger<SubscriptionProcessor>>(),
            _apiClientMock.Object,
            EnrichmentTestHelper.CreateService(videoParser),
            EnrichmentTestHelper.CreateMerger(),
            Mock.Of<ILocalMediaScanner>(),
            new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>()),
            Mock.Of<IFFmpegService>(),
            Mock.Of<IDownloadHistoryRepository>(),
            configurationMock.Object,
            Mock.Of<IDownloadQueueManager>(),
            new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), Mock.Of<IFFmpegService>()));
    }

    public static TheoryData<string, SeriesSettings, string?> Items => new()
    {
        // an interview without a number
        { "A-ha-Sänger Morten Harket im Interview", new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveInterviews = true }, "interviews/A-ha-Sänger Morten Harket im Interview{0}.mkv" },
        { "A-ha-Sänger Morten Harket im Interview", new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveInterviews = false }, null },
        { "A-ha-Sänger Morten Harket im Interview", new SeriesSettings { EnforceSeriesParsing = true }, null },
        { "A-ha-Sänger Morten Harket im Interview", new SeriesSettings(), "A-ha-Sänger Morten Harket im Interview{0}/A-ha-Sänger Morten Harket im Interview{0}.mkv" },

        // an interview that is an episode
        { "Gavin Newsom im Interview (S2026/E163)", new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveInterviews = false, EnforceSeriesParsing = true }, "Staffel 2026/S2026E163 - Gavin Newsom im Interview{0}.mkv" },
    };

    [Theory]
    [MemberData(nameof(Items))]
    public async Task GetJobsForSubscriptionAsync_ShouldTreatAnInterviewAsInterview_WithAndWithoutDateInTheTitle(string title, SeriesSettings settings, string? expectedFile)
    {
        // Arrange
        SetItem(title);
        MetadataSettings[] metadata =
        [
            new(),
            new() { AppendDateToTitle = true },
            new() { AppendTimeToTitle = true },
            new() { AppendDateToTitle = true, AppendTimeToTitle = true },
        ];
        string[] suffixes = [string.Empty, " - 2026-12-17", " - 21-00", " - 2026-12-17 21-00"];

        foreach (var (setting, suffix) in metadata.Zip(suffixes))
        {
            var subscription = new Subscription { Name = "Kulturzeit", Download = new DownloadSettings { DownloadPath = "/abo" }, Series = settings, Metadata = setting };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            var files = jobs.Select(job => Path.GetRelativePath("/abo", Assert.Single(job.DownloadItems).DestinationPath).Replace('\\', '/'));
            string[] expected = expectedFile is null ? [] : [expectedFile.Replace("{0}", suffix, StringComparison.Ordinal)];
            Assert.Equal(expected, files);
        }
    }

    [Theory]
    [InlineData("Das Interview (S01/E05)", true)]
    [InlineData("Interview zu Folge 448 \"Ungeduld\" mit Dieter Bellmann", false)]
    [InlineData("Extra zur Folge 498: Interview mit Beatrice Richter", false)]
    [InlineData("11. Etappe - Sieger Jonas Abrahamsen im Interview", false)]
    [InlineData("Interview mit Fred Zinnemann (1961)", false)]
    [InlineData("Die 4x100-m-Staffel im Interview", false)]
    [InlineData("Die deutsche 4x100 Meter Staffel der Frauen im Interview", false)]
    public async Task GetJobsForSubscriptionAsync_ShouldOnlyKeepInterviewsWithSeasonAndEpisode_WhenInterviewsAreNotSaved(string title, bool expectedJob)
    {
        // Arrange
        SetItem(title);
        var subscription = new Subscription
        {
            Name = "Kulturzeit",
            Download = new DownloadSettings { DownloadPath = "/abo" },
            Series = new SeriesSettings { TreatNonEpisodesAsExtras = true, SaveInterviews = false },
        };

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(expectedJob ? 1 : 0, jobs.Count);
    }

    [Theory]
    [InlineData("Interview zu Folge 448 mit Jakob D’Aprile", "interviews/Interview zu Folge 448 mit Jakob D’Aprile.mkv")]
    [InlineData("Interview mit Fred Zinnemann (1961)", "interviews/Interview mit Fred Zinnemann (1961).mkv")]
    [InlineData("Behind the Scenes zu Folge 461", "extras/Behind the Scenes zu Folge 461.mkv")]
    public async Task GetJobsForSubscriptionAsync_ShouldPutVideosAboutAnEpisodeIntoTheExtras(string title, string expectedFile)
    {
        // Arrange
        SetItem(title);
        var subscription = new Subscription
        {
            Name = "In aller Freundschaft",
            Download = new DownloadSettings { DownloadPath = "/abo" },
            Series = new SeriesSettings { TreatNonEpisodesAsExtras = true },
        };

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        var path = Assert.Single(Assert.Single(jobs).DownloadItems).DestinationPath;
        Assert.Equal(expectedFile, Path.GetRelativePath("/abo", path).Replace('\\', '/'));
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldStillTakeOtherVideosForEpisodes_WithDateInTheTitle()
    {
        // Arrange
        SetItem("Das Magazin");
        var subscription = new Subscription
        {
            Name = "Kulturzeit",
            Download = new DownloadSettings { DownloadPath = "/abo" },
            Series = new SeriesSettings { EnforceSeriesParsing = true },
            Metadata = new MetadataSettings { AppendDateToTitle = true },
        };

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

        // Assert
        Assert.True(Assert.Single(jobs).ItemInfo.IsShow);
    }

    private void SetItem(string title) => _apiClientMock
        .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new QueryResultDto
        {
            QueryInfo = new QueryInfoDto { TotalResults = 1 },
            Groups =
            [
                ResultGroupDto.FromSingleVersion(new ResultItemDto
                {
                    Id = "1",
                    Channel = "3Sat",
                    Topic = "Kulturzeit",
                    Title = title,
                    Description = string.Empty,
                    Timestamp = new DateTimeOffset(2026, 12, 17, 20, 0, 0, TimeSpan.Zero),
                    VideoUrls = [new VideoUrlDto { Url = "https://3sat.de/1.mp4", Quality = 3 }],
                    SubtitleUrls = [],
                    ExternalIds = [],
                }),
            ],
        });
}
