using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Library;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadJobFactoryTests
{
    private const string EntryTitle = "Tatort: Zerrissen (S02/E05)";

    private readonly PluginConfiguration _configuration = new() { Paths = { DefaultSubscriptionShowPath = "/abo", DefaultManualShowPath = "/manuell" } };
    private readonly Mock<IVideoQualitySelector> _qualitySelectorMock = new();
    private readonly Mock<IEmbeddedMetadataReader> _metadataReaderMock = new();
    private readonly Mock<IDownloadQueueManager> _queueMock = new();
    private readonly DownloadJobFactory _factory;

    private readonly ResultItemDto _entry = new()
    {
        Id = "id",
        Channel = "ARD",
        Topic = "Tatort",
        Title = EntryTitle,
        Description = "Beschreibung",
        VideoUrls = [new VideoUrlDto { Url = "https://example.org/video.mp4", Quality = 3 }],
        SubtitleUrls =
        [
            new SubtitleUrlDto { Url = "https://example.org/sub.xml", Type = SubtitleType.TTML },
            new SubtitleUrlDto { Url = "https://example.org/sub.vtt", Type = SubtitleType.WEBVTT },
            new SubtitleUrlDto { Url = "https://example.org/sub", Type = SubtitleType.Unknown },
        ],
        ExternalIds = [],
    };

    private readonly VideoInfo _videoInfo = new() { Topic = "Tatort", Title = "Zerrissen", SeasonNumber = 2, EpisodeNumber = 5, IsShow = true };

    public DownloadJobFactoryTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);
        _qualitySelectorMock
            .Setup(x => x.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls);
        _factory = SubscriptionProcessorFactory.CreateJobFactory(
            new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>()),
            _qualitySelectorMock.Object,
            _metadataReaderMock.Object,
            _queueMock.Object);
    }

    [Theory]
    [InlineData(false, false, DownloadType.FFmpegDownload, ".mkv")]
    [InlineData(true, false, DownloadType.AudioExtraction, ".eng.mka")]
    [InlineData(false, true, DownloadType.StreamingUrl, ".deu.strm")]
    public async Task CreateAsync_ShouldCreateTheMainFile(bool isEnglish, bool useLinks, DownloadType expectedType, string expectedExtension)
    {
        // Arrange
        var subscription = new Subscription { Name = "Tatort", Download = new DownloadSettings { UseStreamingUrlFiles = useLinks } };
        _videoInfo.Language = isEnglish ? "eng" : "deu";

        // Act
        var job = await CreateForSubscriptionAsync(subscription, false);

        // Assert
        var item = Assert.Single(job.DownloadItems);
        Assert.Equal(("https://example.org/video.mp4", expectedType), (item.SourceUrl, item.JobType));
        Assert.Same(subscription.Download, item.Quality);
        Assert.Equal("/abo/Tatort/Staffel 2/S02E05 - Zerrissen" + expectedExtension, item.DestinationPath.Replace('\\', '/'));
    }

    [Theory]
    [InlineData("deu", "https://ard.de/1", 5400, true)] // the same video, listed twice
    [InlineData("eng", "https://ard.de/1", 5400, false)]
    [InlineData("deu", "https://ard.de/2", 1500, false)] // another programme with the same title
    public async Task PlaceAsync_ShouldOnlyWaitForThePendingVideo_WhenItIsAnotherOne(string language, string page, int seconds, bool isPlaced)
    {
        // Arrange: a film, whose first entry is still in the queue
        var subscription = new Subscription { Name = "Filme" };
        _videoInfo.SeasonNumber = _videoInfo.EpisodeNumber = null;
        var version = new PlannedVersion(
            _entry with { WebsiteUrl = "https://ard.de/1", Duration = TimeSpan.FromMinutes(90) },
            DownloadPlanner.CreatePlan(_videoInfo, PlanSettings.Of(subscription)));
        _queueMock.Setup(x => x.IsPending(It.IsAny<string>())).Returns(true);
        _queueMock.Setup(x => x.FindPending(It.IsAny<string>())).Returns(new DownloadJob
        {
            ItemId = "first",
            ItemInfo = new VideoInfo { Title = "Zerrissen", Language = language },
            MediaMetadata = new MediaMetadata { Id = "first", Channel = "ARD", Language = language, WebsiteUrl = page, DurationSeconds = seconds },
        });

        // Act
        var placed = await _factory.PlaceAsync(version, JobSettings.ForSubscription(subscription, false), CancellationToken.None);

        // Assert
        Assert.Equal(isPlaced ? version : null, placed);
    }

    [Fact]
    public async Task CreateAsync_ShouldNameTheJobAfterThePlan_ForASubscriptionOnly()
    {
        // Act
        var subscriptionJob = await CreateForSubscriptionAsync(new Subscription { Name = "Tatort" }, false);
        var manualJob = await CreateManuallyAsync(false);

        // Assert
        Assert.Equal(("Zerrissen", EntryTitle), (subscriptionJob.Title, manualJob.Title));
        Assert.Equal(("id", "id"), (subscriptionJob.ItemId, manualJob.ItemId));
        Assert.Equal("/manuell/Tatort/Staffel 2/S02E05 - Zerrissen.mkv", Assert.Single(manualJob.DownloadItems).DestinationPath.Replace('\\', '/'));
        Assert.Equal((2, 5), (manualJob.ItemInfo.SeasonNumber, manualJob.ItemInfo.EpisodeNumber));
    }

    [Theory]
    [InlineData(false, false, "")]
    [InlineData(false, true, "sub.xml > S02E05 - Zerrissen.deu.ttml, sub.vtt > S02E05 - Zerrissen.deu.vtt")] // every known format
    [InlineData(true, false, "")]
    [InlineData(true, true, "sub.vtt > S02E05 - Zerrissen.deu.vtt")] // the best one
    public async Task CreateAsync_ShouldAddTheSubtitles(bool isManual, bool downloadSubtitles, string expected)
    {
        // Arrange: a manual download knows its format beforehand
        _videoInfo.SubtitleType = isManual ? SubtitleType.WEBVTT : null;

        // Act
        var job = isManual ? await CreateManuallyAsync(downloadSubtitles) : await CreateForSubscriptionAsync(new Subscription { Name = "Tatort" }, downloadSubtitles);

        // Assert
        var subtitles = job.DownloadItems.Where(item => item.JobType == DownloadType.SubtitleDownload);
        Assert.Equal(expected, string.Join(", ", subtitles.Select(item => $"{Path.GetFileName(item.SourceUrl)} > {Path.GetFileName(item.DestinationPath)}")));

        // Noted in any case, for the subtitle provider
        Assert.Equal("https://example.org/sub.vtt", job.MediaMetadata?.SubtitleUrl);
    }

    [Theory]
    [InlineData("deu", "https://example.org/sub.vtt")]
    [InlineData("fra", null)]
    public async Task CreateAsync_ShouldOnlyNoteGermanSubtitles_ForTheSubtitleProvider(string language, string? expected)
    {
        // Arrange
        var entry = _entry with { SubtitleUrls = [new SubtitleUrlDto { Url = "https://example.org/sub.vtt", Type = SubtitleType.WEBVTT, Language = language }] };
        var subscription = new Subscription { Name = "Tatort" };
        var version = new PlannedVersion(entry, DownloadPlanner.CreatePlan(_videoInfo, PlanSettings.Of(subscription)));

        // Act
        var result = await _factory.CreateAsync(version, JobSettings.ForSubscription(subscription, true), CancellationToken.None);

        // Assert
        Assert.Equal(expected, result.Job!.MediaMetadata?.SubtitleUrl);
        Assert.Equal($"S02E05 - Zerrissen.{language}.vtt", Path.GetFileName(result.Job.DownloadItems.Last().DestinationPath));
    }

    [Fact]
    public async Task CreateAsync_ShouldKeepBothFormatsOfTheArd_ApartForTheOriginal()
    {
        // Arrange: only next to the original, the language of the German subtitles is named
        _videoInfo.Language = "fra";
        var entry = _entry with { SubtitleUrls = _entry.SubtitleUrls.Select(subtitle => subtitle with { Language = "deu" }).ToList() };
        var subscription = new Subscription { Name = "Tatort", Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } };
        var version = new PlannedVersion(entry, DownloadPlanner.CreatePlan(_videoInfo, PlanSettings.Of(subscription)));

        // Act
        var result = await _factory.CreateAsync(version, JobSettings.ForSubscription(subscription, true), CancellationToken.None);

        // Assert
        Assert.Equal(
            ["video.mp4 > S02E05 - Zerrissen.fra.mkv", "sub.xml > S02E05 - Zerrissen.fra.deu.ttml", "sub.vtt > S02E05 - Zerrissen.fra.deu.vtt"],
            result.Job!.DownloadItems.Select(item => $"{Path.GetFileName(item.SourceUrl)} > {Path.GetFileName(item.DestinationPath)}"));
    }

    [Theory]
    [InlineData("Eigener Untertitel.vtt", "Eigener Untertitel.vtt")]
    [InlineData("a/b.vtt", "a_b.vtt")]
    [InlineData("", "S02E05 - Zerrissen.deu.vtt")]
    [InlineData(null, "S02E05 - Zerrissen.deu.vtt")]
    public async Task CreateAsync_ShouldUseTheChosenFolderAndNames_EvenWithoutADefaultFolder(string? subtitleName, string expectedSubtitle)
    {
        // Arrange
        _configuration.Paths.DefaultManualShowPath = string.Empty;
        _videoInfo.SubtitleType = SubtitleType.WEBVTT;

        // Act
        var job = await CreateManuallyAsync(true, new CustomPaths("/eigener/ordner", "Mein Film.mkv", subtitleName));

        // Assert
        Assert.Equal(["/eigener/ordner/Mein Film.mkv", "/eigener/ordner/" + expectedSubtitle], job.DownloadItems.Select(item => item.DestinationPath.Replace('\\', '/')));
    }

    [Theory]
    [InlineData("Tatort Kiel", 2, "Tatort Kiel")]
    [InlineData("", 2, "Tatort")] // the topic
    [InlineData("Tatort Kiel", null, "")] // no episode of a series
    public async Task CreateAsync_ShouldDescribeTheVideoInTheNfo_IfWanted(string subscriptionName, int? season, string expectedShow)
    {
        // Arrange
        _videoInfo.SeasonNumber = season;
        var metadata = new MetadataSettings { CreateNfo = true };

        // Act
        var job = await CreateForSubscriptionAsync(new Subscription { Name = subscriptionName, Metadata = metadata }, false);
        var withoutNfo = await CreateForSubscriptionAsync(new Subscription { Name = subscriptionName }, false);

        // Assert
        Assert.NotNull(job.NfoMetadata);
        Assert.Equal((expectedShow, "Zerrissen", "ARD", season), (job.NfoMetadata.Show, job.NfoMetadata.Title, job.NfoMetadata.Studio, job.NfoMetadata.Season));
        Assert.Equal(Path.ChangeExtension(Assert.Single(job.DownloadItems).DestinationPath, ".nfo"), job.NfoMetadata.FilePath);
        Assert.Null(withoutNfo.NfoMetadata);
    }

    [Fact]
    public async Task CreateAsync_ShouldSayThatNoFolderIsConfigured_WithoutLookingIntoTheStreams()
    {
        // Arrange
        _configuration.Paths.DefaultSubscriptionShowPath = string.Empty;

        // Act
        var result = await CreateAsync(new Subscription { Name = "Tatort" }, false);

        // Assert
        Assert.Null(result.Job);
        Assert.Equal(JobFailure.NoPath, result.Failure);
        Assert.False(string.IsNullOrEmpty(result.Text));
        _qualitySelectorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CreateAsync_ShouldAskForTheQualityOfTheSubscription_AndSayThatNothingFits()
    {
        // Arrange
        var subscription = new Subscription { Name = "Tatort", Download = new DownloadSettings { MinHeight = 2160 } };
        _qualitySelectorMock.Setup(x => x.GetOrderedCandidatesAsync(_entry.VideoUrls, subscription.Download, It.IsAny<CancellationToken>())).ReturnsAsync([]);

        // Act
        var result = await CreateAsync(subscription, false);

        // Assert
        Assert.Null(result.Job);
        Assert.Equal(JobFailure.NoVideoUrl, result.Failure);
        Assert.False(string.IsNullOrEmpty(result.Text));
    }

    [Fact]
    public async Task CreateAsync_ShouldUseTheDefaultQuality_ForAManualDownload()
    {
        // Act
        await CreateManuallyAsync(false);

        // Assert
        _qualitySelectorMock.Verify(x => x.GetOrderedCandidatesAsync(_entry.VideoUrls, _configuration.SubscriptionDefaults.DownloadSettings, It.IsAny<CancellationToken>()), Times.Once);
    }

    private Task<JobResult> CreateAsync(Subscription subscription, bool downloadSubtitles) => _factory.CreateAsync(
        new PlannedVersion(_entry, DownloadPlanner.CreatePlan(_videoInfo, PlanSettings.Of(subscription))),
        JobSettings.ForSubscription(subscription, downloadSubtitles),
        CancellationToken.None);

    private async Task<DownloadJob> CreateForSubscriptionAsync(Subscription subscription, bool downloadSubtitles)
    {
        var result = await CreateAsync(subscription, downloadSubtitles);
        Assert.Null(result.Failure);
        return result.Job!;
    }

    private async Task<DownloadJob> CreateManuallyAsync(bool downloadSubtitles, CustomPaths? paths = null)
    {
        var version = new PlannedVersion(_entry, DownloadPlanner.PlanManualDownload(_videoInfo));
        var result = await _factory.CreateAsync(version, JobSettings.ForManualDownload(_configuration, downloadSubtitles, paths), CancellationToken.None);
        Assert.Null(result.Failure);
        return result.Job!;
    }
}
