using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MediathekViewDL.Api.Controller;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Api.Models.Enums;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Library;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Where a download started by hand ends up: the direct download and the names the advanced dialog suggests.
/// </summary>
public class ManualDownloadTests
{
    private const string ArteTopic = "Fernsehfilme und Serien - Serien";
    private const string BeforeignersSeason1 = "https://www.arte.tv/de/videos/129848-001-A/beforeigners-moerderische-zeiten-staffel-1-1-6/";
    private const string BeforeignersSeason2 = "https://www.arte.tv/de/videos/129849-001-A/beforeigners-moerderische-zeiten-staffel-2-1-6/";

    private static readonly SubtitleUrlDto Vtt = new() { Url = "https://api.ardmediathek.de/player-service/subtitle/webvtt/urn:ard:subtitle:1.vtt", Type = SubtitleType.WEBVTT };
    private static readonly SubtitleUrlDto Ttml = new() { Url = "https://api.ardmediathek.de/player-service/subtitle/ebutt/urn:ard:subtitle:1", Type = SubtitleType.TTML };

    private readonly List<DownloadJob> _queuedJobs = [];
    private readonly PluginConfiguration _configuration;
    private readonly DownloadsController _downloadsController;
    private readonly ItemsController _itemsController;

    public ManualDownloadTests()
    {
        _configuration = new PluginConfiguration
        {
            Paths = { DefaultManualShowPath = "/shows", DefaultManualMoviePath = "/movies" },
            Download = { MinFreeDiskSpaceBytes = 0, DownloadSubtitles = true },
        };
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(_configuration);
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);

        var queueMock = new Mock<IDownloadQueueManager>();
        queueMock
            .Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>()))
            .Callback((DownloadJob job, Guid? _) => _queuedJobs.Add(job));

        var videoParser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        var fileNameBuilder = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>());
        _downloadsController = new DownloadsController(
            queueMock.Object,
            Mock.Of<IDownloadHistoryRepository>(),
            configurationMock.Object,
            EnrichmentTestHelper.CreateService(videoParser),
            fileNameBuilder,
            new DownloadJobFactory(fileNameBuilder, SubscriptionProcessorFactory.CreateQualitySelector(), Mock.Of<IEmbeddedMetadataReader>(), Mock.Of<IDownloadQueueManager>()),
            Mock.Of<ILogger<DownloadsController>>());
        _itemsController = new ItemsController(EnrichmentTestHelper.CreateService(videoParser), fileNameBuilder, Mock.Of<ILogger<ItemsController>>());
    }

    [Theory]
    [InlineData("Beforeigners - Mörderische Zeiten - Staffel 1 (1/6)", BeforeignersSeason1, "Beforeigners - Mörderische Zeiten/Staffel 1/S01E01 - Beforeigners - Mörderische Zeiten.mkv")]
    [InlineData("Beforeigners - Mörderische Zeiten - Staffel 2 (1/6)", BeforeignersSeason2, "Beforeigners - Mörderische Zeiten/Staffel 2/S02E01 - Beforeigners - Mörderische Zeiten.mkv")]
    [InlineData("Beforeigners - Mörderische Zeiten - (1/6)", BeforeignersSeason2, "Beforeigners - Mörderische Zeiten/Staffel 2/S02E01 - Beforeigners - Mörderische Zeiten.mkv")]
    [InlineData("Hungry - Staffel 1 (3/6) - Crush", "https://www.arte.tv/de/videos/117755-003-A/hungry-staffel-1-3-6/", "Hungry/Staffel 1/S01E03 - Hungry - (3_6) - Crush.mkv")]
    public async Task Download_ShouldTakeSeriesSeasonAndEpisode_FromArte(string title, string websiteUrl, string expectedPath)
    {
        // Arrange
        var item = CreateItem(ArteTopic, title, websiteUrl);

        // Act
        await _downloadsController.Download(item, CancellationToken.None);

        // Assert
        var job = Assert.Single(_queuedJobs);
        Assert.Equal("/shows/" + expectedPath, NormalizePath(job.DownloadItems.First().DestinationPath));
        Assert.Equal(job.ItemInfo.SeasonNumber, job.MediaMetadata?.SeasonNumber);
        Assert.Equal(job.ItemInfo.EpisodeNumber, job.MediaMetadata?.EpisodeNumber);
    }

    [Theory]
    [InlineData("Serie", "Serie: Die Reise (S02/E03)", "https://www.arte.tv/de/videos/1-A/serie-staffel-4-5-6/", "/shows/Serie/Staffel 2/S02E03 - Die Reise.mkv")]
    [InlineData("Kino - Filme", "Flow", "https://www.arte.tv/de/videos/127960-000-A/flow/", "/movies/Flow/Flow.mkv")]
    [InlineData("Teamgeist - Unser Weg", "Teamgeist - Unser Weg (6/8)", "https://on.orf.at/video/14352671/teamgeist-unser-weg-6-8", "/movies/Teamgeist - Unser Weg (6_8)/Teamgeist - Unser Weg (6_8).mkv")]
    [InlineData("Dokus - Reihen", "Die Insel (1/3)", "https://www.ardmediathek.de/video/die-insel-staffel-1-1-3/Y3JpZDovL2FyZC5kZQ", "/movies/Die Insel (1_3)/Die Insel (1_3).mkv")]
    public async Task Download_ShouldKeepTopicAndTitle_WithoutAnArteSeason(string topic, string title, string websiteUrl, string expectedPath)
    {
        // Arrange
        var item = CreateItem(topic, title, websiteUrl);

        // Act
        await _downloadsController.Download(item, CancellationToken.None);

        // Assert
        var job = Assert.Single(_queuedJobs);
        Assert.Equal(expectedPath, NormalizePath(job.DownloadItems.First().DestinationPath));
    }

    [Theory]
    [InlineData("Beforeigners - Mörderische Zeiten - Staffel 2 (1/6)", BeforeignersSeason2)]
    [InlineData("Flow", "https://www.arte.tv/de/videos/127960-000-A/flow/")]
    public async Task GetRecommendedPath_ShouldSuggestThePathOfTheDirectDownload(string title, string websiteUrl)
    {
        // Arrange
        var item = CreateItem(ArteTopic, title, websiteUrl);
        await _downloadsController.Download(item, CancellationToken.None);
        var directPath = Assert.Single(_queuedJobs).DownloadItems.First().DestinationPath;

        // Act: the dialog sends the parsed item back to get the suggested names.
        var videoInfo = GetValue(await _itemsController.ParseSearchItem(item, CancellationToken.None));
        var suggested = GetValue(_itemsController.GetRecommendedPath(videoInfo));

        // Assert
        Assert.Equal(directPath, Path.Combine(suggested.Path, suggested.FileName));
    }

    [Theory]
    [MemberData(nameof(Subtitles))]
    public async Task Download_ShouldNameTheSubtitleAfterItsFormat(SubtitleUrlDto[] subtitles, string expectedUrl, string expectedName)
    {
        // Arrange
        var item = CreateItem("Tatort", "Murot und das 1000-jährige Reich", string.Empty) with { SubtitleUrls = subtitles };

        // Act
        await _downloadsController.Download(item, CancellationToken.None);

        // Assert
        AssertSubtitle(expectedUrl, expectedName);
    }

    [Theory]
    [MemberData(nameof(Subtitles))]
    public async Task AdvancedDownload_ShouldNameTheSubtitleAfterItsFormat_WithSuggestedAndWithoutName(SubtitleUrlDto[] subtitles, string expectedUrl, string expectedName)
    {
        // Arrange
        var item = CreateItem("Tatort", "Murot und das 1000-jährige Reich", string.Empty) with { SubtitleUrls = subtitles };
        var suggested = GetValue(_itemsController.GetRecommendedPath(SendThroughBrowser(GetValue(await _itemsController.ParseSearchItem(item, CancellationToken.None)))));
        Assert.Equal(expectedName, suggested.SubtitleName);

        foreach (var subtitleName in new[] { suggested.SubtitleName, string.Empty })
        {
            _queuedJobs.Clear();
            var options = new AdvancedDownloadOptions
            {
                Item = item,
                DownloadPath = "/movies",
                FileName = suggested.FileName,
                DownloadSubtitles = true,
                SubtitleName = subtitleName,
            };

            // Act
            await _downloadsController.AdvancedDownload(options, CancellationToken.None);

            // Assert
            AssertSubtitle(expectedUrl, expectedName);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Subtitles_ShouldFollowTheSetting_ButTheDialogHasItsOwnSwitch(bool setting, bool dialog)
    {
        // Arrange
        _configuration.Download.DownloadSubtitles = setting;
        var item = CreateItem("Tatort", "Murot", string.Empty) with { SubtitleUrls = [Vtt] };

        // Act
        await _downloadsController.Download(item, CancellationToken.None);
        await _downloadsController.AdvancedDownload(new AdvancedDownloadOptions { Item = item, DownloadPath = "/movies", FileName = "Murot.mkv", DownloadSubtitles = dialog }, CancellationToken.None);

        // Assert
        Assert.Equal([setting, dialog], _queuedJobs.Select(job => job.DownloadItems.Any(i => i.JobType == DownloadType.SubtitleDownload)));
    }

    [Fact]
    public async Task AdvancedDownload_ShouldKeepTheSubtitleNameTheUserTyped()
    {
        // Arrange
        var item = CreateItem("Tatort", "Murot", string.Empty) with { SubtitleUrls = [Vtt] };
        var options = new AdvancedDownloadOptions { Item = item, DownloadPath = "/movies", FileName = "Murot.mkv", DownloadSubtitles = true, SubtitleName = "Eigener Name.de.srt" };

        // Act
        await _downloadsController.AdvancedDownload(options, CancellationToken.None);

        // Assert
        AssertSubtitle(Vtt.Url, "Eigener Name.de.srt");
    }

    [Theory]
    [InlineData("nothing", ApiErrorId.InvalidItem)]
    [InlineData("no address", ApiErrorId.InvalidItem)]
    [InlineData("no folder", ApiErrorId.InvalidPath)]
    [InlineData("disk full", ApiErrorId.InsufficientDiskSpace)]
    public async Task Download_ShouldSayWhatIsWrong(string problem, ApiErrorId expectedError)
    {
        // Arrange
        var item = problem == "nothing" ? null : CreateItem("Tatort", "Murot", string.Empty);
        ApplyProblem(problem, ref item);

        // Act
        var result = await _downloadsController.Download(item, CancellationToken.None);

        // Assert
        AssertError(expectedError, result);
    }

    [Theory]
    [InlineData("no address", "/movies", "Murot.mkv", ApiErrorId.InvalidItem)]
    [InlineData("", "", "Murot.mkv", ApiErrorId.InvalidOptions)]
    [InlineData("", "/movies", " ", ApiErrorId.InvalidOptions)]
    [InlineData("", "/etc", "Murot.mkv", ApiErrorId.UnsafePath)]
    [InlineData("", "/movies", "../Murot.mkv", ApiErrorId.InvalidFilename)]
    [InlineData("disk full", "/movies", "Murot.mkv", ApiErrorId.InsufficientDiskSpace)]
    public async Task AdvancedDownload_ShouldSayWhatIsWrong(string problem, string path, string fileName, ApiErrorId expectedError)
    {
        // Arrange
        var item = CreateItem("Tatort", "Murot", string.Empty);
        ApplyProblem(problem, ref item);
        var options = new AdvancedDownloadOptions { Item = item!, DownloadPath = path, FileName = fileName };

        // Act
        var result = await _downloadsController.AdvancedDownload(options, CancellationToken.None);

        // Assert
        AssertError(expectedError, result);
    }

    public static TheoryData<SubtitleUrlDto[], string, string> Subtitles() => new()
    {
        { [Vtt], Vtt.Url, "Murot und das 1000-jährige Reich.deu.vtt" },
        { [Ttml], Ttml.Url, "Murot und das 1000-jährige Reich.deu.ttml" },
        { [Ttml, Vtt], Vtt.Url, "Murot und das 1000-jährige Reich.deu.vtt" }, // WebVTT is preferred
    };

    // The dialog gets the parsed item as JSON and sends it back; Jellyfin writes enums as text.
    private static VideoInfo SendThroughBrowser(VideoInfo videoInfo)
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        return JsonSerializer.Deserialize<VideoInfo>(JsonSerializer.Serialize(videoInfo, options), options)!;
    }

    private void ApplyProblem(string problem, ref ResultItemDto? item)
    {
        switch (problem)
        {
            case "no address":
                item = item! with { VideoUrls = [] };
                break;
            case "no folder":
                _configuration.Paths.DefaultManualMoviePath = string.Empty;
                break;
            case "disk full":
                _configuration.Paths.DefaultManualMoviePath = Path.GetTempPath(); // has to exist
                _configuration.Paths.DefaultSubscriptionMoviePath = "/movies"; // still allowed
                _configuration.Download.MinFreeDiskSpaceBytes = long.MaxValue;
                break;
        }
    }

    private void AssertError(ApiErrorId expectedError, IActionResult result)
    {
        var error = Assert.IsType<ApiErrorDto>(Assert.IsType<BadRequestObjectResult>(result).Value);
        Assert.Equal(expectedError, error.Id);
        Assert.Empty(_queuedJobs);
    }

    private void AssertSubtitle(string expectedUrl, string expectedName)
    {
        var subtitle = Assert.Single(Assert.Single(_queuedJobs).DownloadItems, i => i.JobType == DownloadType.SubtitleDownload);
        Assert.Equal(expectedUrl, subtitle.SourceUrl);
        Assert.Equal(expectedName, Path.GetFileName(subtitle.DestinationPath));
    }

    private static ResultItemDto CreateItem(string topic, string title, string websiteUrl) => new()
    {
        Id = "1",
        Channel = "ARTE.DE",
        Topic = topic,
        Title = title,
        Description = string.Empty,
        WebsiteUrl = websiteUrl,
        VideoUrls = [new VideoUrlDto { Url = "https://arte.tv/video.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private static T GetValue<T>(ActionResult<T> result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
