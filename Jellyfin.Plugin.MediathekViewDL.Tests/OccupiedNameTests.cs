using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// The main video of an arte programme has no language in its name. Another version can want the same name later.
/// </summary>
public sealed class OccupiedNameTests : IDisposable
{
    private readonly DirectoryInfo _library = Directory.CreateTempSubdirectory("occupied-name");
    private readonly Mock<IEmbeddedMetadataReader> _readerMock = new();
    private readonly Mock<ILocalMediaScanner> _scannerMock = new();
    private readonly string _video;

    public OccupiedNameTests()
    {
        var folder = _library.CreateSubdirectory("Beforeigners").CreateSubdirectory("Staffel 2");
        _video = Path.Combine(folder.FullName, "S02E06 - Beforeigners.mkv");
    }

    public void Dispose() => _library.Delete(recursive: true);

    [Theory]
    [InlineData("fra", "VA de", ".deu.mkv .deu.deu.vtt")] // the German version came later
    [InlineData("und", "VA de", ".deu.mkv .deu.deu.vtt")]
    [InlineData("deu", "VF fr", ".fra.mkv .fra.fra.vtt")] // the subscription wants another language now
    [InlineData("deu", "VA de", ".mkv .deu.vtt")] // the same version
    [InlineData("fra", "VE[ESP] de", ".spa.mkv .spa.deu.vtt")]
    [InlineData("fra", "VO fr", ".mkv .fra.vtt")] // without a code in the address of the file, it could be the same one
    [InlineData("und", "VF fr", ".mkv .fra.vtt")]
    [InlineData("deu", "VO fr", ".und.mkv .und.fra.vtt")]
    [InlineData("fra VF", "VO fr", ".und.mkv .und.fra.vtt")] // the original is no French one, that would be VOF
    [InlineData("und VO", "VF fr", ".fra.mkv .fra.fra.vtt")]
    [InlineData("eng VO", "VO fr", ".mkv .fra.vtt")] // the subscription names the language of the original
    [InlineData("fra VOF", "VF fr", ".mkv .fra.vtt")]
    [InlineData(null, "VA de", ".mkv .deu.vtt")] // from before the plugin noted the language
    [InlineData(" VF", "VA de", ".deu.mkv .deu.deu.vtt")] // but the address of the video tells it
    [InlineData("", "VA de", ".mkv .deu.vtt")]
    public async Task GetJobsForSubscriptionAsync_ShouldNameTheLanguage_WhenAnotherOneHasTheName(string? existing, string listed, string expected)
    {
        // Arrange
        await CreateVideoAsync(existing);

        // Act
        var job = Assert.Single(await GetJobsAsync(listed, "arte.tv"));

        // Assert
        Assert.Equal(expected, string.Join(' ', job.DownloadItems.Select(item => item.DestinationPath[(_video.Length - ".mkv".Length)..])));
    }

    [Theory]
    [InlineData("fra", "VA de", 3000, 3000, false, ".deu.default.mka .deu.vtt")] // Jellyfin plays German first, although the video is French
    [InlineData("fra", "VA de", 3000, 3001, false, ".deu.default.mka .deu.vtt")] // rounded
    [InlineData("fra", "VA de", 3000, 3002, false, ".deu.mkv .deu.deu.vtt")] // the sound would not fit
    [InlineData("fra", "VA de", 3002, 3000, false, ".deu.mkv .deu.deu.vtt")]
    [InlineData("fra", "VA de", null, 3000, false, ".deu.mkv .deu.deu.vtt")]
    [InlineData("fra", "VA de", 3000, 0, false, ".deu.mkv .deu.deu.vtt")]
    [InlineData("fra", "VA de", 3000, 3000, true, ".deu.mkv .deu.deu.vtt")] // the subscription wants whole videos
    [InlineData("deu", "VF fr", 3000, 3000, false, ".fra.mka .fra.vtt")] // any other language only adds itself
    [InlineData("deu", "VA de", 3000, 3000, false, ".mkv .deu.vtt")]
    public async Task GetJobsForSubscriptionAsync_ShouldOnlyAddTheSoundtrack_WhenTheVideoIsThereInAnotherLanguage(
        string existing, string listed, int? existingSeconds, int seconds, bool wantsVideos, string expected)
    {
        // Arrange
        await CreateVideoAsync(existing, existingSeconds);

        // Act
        var job = Assert.Single(await GetJobsAsync(listed, "arte.tv", new DownloadSettings { DownloadFullVideoForSecondaryAudio = wantsVideos }, seconds));

        // Assert
        Assert.Equal(expected, string.Join(' ', job.DownloadItems.Select(item => item.DestinationPath[(_video.Length - ".mkv".Length)..])));
    }

    [Theory]
    [InlineData("https://www.arte.tv/fr/videos/129848-012-A/beforeigners-saison-2-6-6/", ".deu.default.mka .deu.vtt")]
    [InlineData("https://www.arte.tv/fr/videos/129848-013-A/beforeigners-saison-2-6-6/", " (129848-012-A).mkv  (129848-012-A).deu.vtt")]
    [InlineData(null, ".deu.default.mka .deu.vtt")] // from before the plugin noted the page
    public async Task GetJobsForSubscriptionAsync_ShouldNotAddTheSoundtrack_OfAnotherProgramme(string? page, string expected)
    {
        // Arrange: as long as the wanted one, and with the same title
        await CreateVideoAsync("fra", 3000, page);

        // Act
        var job = Assert.Single(await GetJobsAsync("VA de", "arte.tv", seconds: 3000));

        // Assert
        Assert.Equal(expected, string.Join(' ', job.DownloadItems.Select(item => item.DestinationPath[(_video.Length - ".mkv".Length)..])));
    }

    [Theory]
    [InlineData("fra", "VF fr", 0)] // the file has no language in its name, but it is the French one
    [InlineData("deu", "VF fr", 1)]
    [InlineData(null, "VF fr", 1)] // unknown, so it counts as German
    [InlineData("und", "VF fr", 1)]
    public async Task GetJobsForSubscriptionAsync_ShouldFindALanguage_ThatIsOnlyNotedInTheFile(string? existing, string listed, int expected)
    {
        // Arrange
        await CreateVideoAsync(existing);
        var cache = new LocalEpisodeCache();
        cache.Add(2, 6, null, _video);
        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(cache);

        // Act
        var jobs = await GetJobsAsync(listed, "arte.tv", new DownloadSettings { EnhancedDuplicateDetection = true });

        // Assert
        Assert.Equal(expected, jobs.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetJobsForSubscriptionAsync_ShouldLookAtAllFilesOfTheEpisode(bool isFrenchFirst)
    {
        // Arrange: neither the order of the files nor a single other language decides
        await CreateVideoAsync("fra");
        var german = Path.ChangeExtension(_video, ".deu.default.mka");
        await File.WriteAllTextAsync(german, string.Empty);
        _readerMock.Setup(x => x.TryReadAsync(german, It.IsAny<CancellationToken>())).ReturnsAsync(new EmbeddedMetadata(new MediaMetadata { Id = "2", Language = "deu" }));
        var cache = new LocalEpisodeCache();
        foreach (var path in isFrenchFirst ? new[] { _video, german } : [german, _video])
        {
            cache.Add(2, 6, null, path);
        }

        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(cache);
        var settings = new DownloadSettings { EnhancedDuplicateDetection = true };

        // Act
        var jobs = new[] { await GetJobsAsync("VA de", "arte.tv", settings), await GetJobsAsync("VF fr", "arte.tv", settings), await GetJobsAsync("VE[ESP] es", "arte.tv", settings) };

        // Assert
        Assert.Equal([0, 0, 1], jobs.Select(found => found.Count));
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldNotLookIntoAFile_WhenTheNameIsFree()
    {
        // Act
        var job = Assert.Single(await GetJobsAsync("VA de", "arte.tv"));

        // Assert
        Assert.Equal(_video, job.DownloadItems.First().DestinationPath);
        _readerMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("fra", "arte.tv", 1)] // the scanner takes a file without a language for German
    [InlineData("deu", "arte.tv", 0)]
    [InlineData(null, "arte.tv", 0)]
    [InlineData("fra", "zdf.de", 1)]
    public async Task GetJobsForSubscriptionAsync_ShouldNotTakeAnotherLanguageForGerman_WhenItScansTheLibrary(string? existing, string website, int expected)
    {
        // Arrange
        await CreateVideoAsync(existing);
        var cache = new LocalEpisodeCache();
        cache.Add(2, 6, null, _video);
        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(cache);

        // Act
        var jobs = await GetJobsAsync("VA de", website, new DownloadSettings { EnhancedDuplicateDetection = true });

        // Assert
        Assert.Equal(expected, jobs.Count);
    }

    [Theory]
    [InlineData("arte.tv", "129848-012-A", 0, 1)]
    [InlineData("arte.tv", "129848-013-A", 1, 2)] // another programme with the same number of the episode, so the name is looked at, too
    [InlineData("zdf.de", "129848-013-A", 0, 0)] // only arte has numbers that tell it, so the file is not even opened
    public async Task GetJobsForSubscriptionAsync_ShouldLookForTheProgramme_InAFileThatNamesItsLanguage(string website, string programme, int expected, int expectedReads)
    {
        // Arrange
        var german = Path.ChangeExtension(_video, ".deu.mkv");
        await File.WriteAllTextAsync(german, string.Empty);
        _readerMock
            .Setup(x => x.TryReadAsync(german, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddedMetadata(new MediaMetadata { Id = "2", Language = "deu", WebsiteUrl = $"https://www.arte.tv/de/videos/{programme}/beforeigners-staffel-2-6-6/" }));
        var cache = new LocalEpisodeCache();
        cache.Add(2, 6, null, german);
        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(cache);

        // Act
        var jobs = await GetJobsAsync("VA de", website, new DownloadSettings { EnhancedDuplicateDetection = true });

        // Assert
        Assert.Equal(expected, jobs.Count);
        _readerMock.Verify(x => x.TryReadAsync(german, It.IsAny<CancellationToken>()), Times.Exactly(expectedReads));
    }

    private async Task CreateVideoAsync(string? language, int? seconds = null, string? page = null)
    {
        await File.WriteAllTextAsync(_video, string.Empty);
        var code = language?.Split(' ').ElementAtOrDefault(1);
        _readerMock.Setup(x => x.TryReadAsync(_video, It.IsAny<CancellationToken>())).ReturnsAsync(new EmbeddedMetadata(new MediaMetadata
        {
            Id = "1",
            Language = language?.Split(' ')[0],
            DurationSeconds = seconds,
            WebsiteUrl = page,
            DownloadUrl = code is null ? "https://example.org/a.mp4" : $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}-STF/129848-012-A.m3u8",
        }));
    }

    private Task<List<Services.Downloading.Models.DownloadJob>> GetJobsAsync(string listed, string website, DownloadSettings? settings = null, int seconds = 0)
    {
        var (code, page) = (listed.Split(' ')[0], listed.Split(' ')[1]);
        var entry = new ResultItemDto
        {
            Id = code,
            Channel = "ARTE",
            Topic = "Serien",
            Title = website == "arte.tv" ? "Beforeigners" : "Beforeigners (S02/E06)",
            Description = string.Empty,
            Duration = TimeSpan.FromSeconds(seconds),
            WebsiteUrl = $"https://www.{website}/{page}/videos/129848-012-A/beforeigners-{(page == "de" ? "staffel" : "saison")}-2-6-6/",
            VideoUrls = [new VideoUrlDto { Url = $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}-ST{(page == "de" ? "A" : "F")}/129848-012-A.m3u8", Quality = 2 }],
            SubtitleUrls = [new SubtitleUrlDto { Url = "https://example.org/untertitel.vtt", Type = SubtitleType.WEBVTT }],
            ExternalIds = [],
        };
        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = 1 }, Groups = [ResultGroupDto.FromSingleVersion(entry)] });
        var configuration = new PluginConfiguration { Paths = { DefaultDownloadPath = _library.FullName } };
        var processor = SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            localMediaScanner: _scannerMock.Object,
            metadataReader: _readerMock.Object);
        var subscription = new Subscription { Name = "Beforeigners", Download = settings ?? new DownloadSettings() };
        return processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);
    }
}
