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
    [InlineData("fra", "zdf.de", 0)] // only the names of arte work like this
    public async Task GetJobsForSubscriptionAsync_ShouldNotTakeAnotherLanguageForGerman_WhenItScansTheLibrary(string? existing, string website, int expected)
    {
        // Arrange
        await CreateVideoAsync(existing);
        var cache = new LocalEpisodeCache();
        cache.Add(2, 6, null, _video);
        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(cache);

        // Act
        var jobs = await GetJobsAsync("VA de", website, scansLibrary: true);

        // Assert
        Assert.Equal(expected, jobs.Count);
    }

    private async Task CreateVideoAsync(string? language)
    {
        await File.WriteAllTextAsync(_video, string.Empty);
        var code = language?.Split(' ').ElementAtOrDefault(1);
        _readerMock.Setup(x => x.ReadAsync(_video, It.IsAny<CancellationToken>())).ReturnsAsync(new MediaMetadata
        {
            Id = "1",
            Language = language?.Split(' ')[0],
            DownloadUrl = code is null ? "https://example.org/a.mp4" : $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}-STF/129848-012-A.m3u8",
        });
    }

    private Task<List<Services.Downloading.Models.DownloadJob>> GetJobsAsync(string listed, string website, bool scansLibrary = false)
    {
        var (code, page) = (listed.Split(' ')[0], listed.Split(' ')[1]);
        var entry = new ResultItemDto
        {
            Id = code,
            Channel = "ARTE",
            Topic = "Serien",
            Title = website == "arte.tv" ? "Beforeigners" : "Beforeigners (S02/E06)",
            Description = string.Empty,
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
        var subscription = new Subscription { Name = "Beforeigners", Download = new DownloadSettings { EnhancedDuplicateDetection = scansLibrary } };
        return processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);
    }
}
