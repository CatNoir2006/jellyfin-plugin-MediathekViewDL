using System.Globalization;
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
/// "Erweiterte Duplikaterkennung" with several versions of an episode: one version in the folder must not
/// stand in for the others.
/// </summary>
public sealed class DuplicateDetectionVersionTests : IDisposable
{
    private const string Regular = "Opfer (S02/E14)";
    private const string English = "Opfer (S02/E14) (Englisch)";
    private const string Original = "Opfer (S02/E14) (Originalversion)";
    private const string AudioDescription = "Opfer (S02/E14) (Audiodeskription)";
    private const string SignLanguage = "Opfer (S02/E14) (mit Gebärdensprache)";
    private const string ClearLanguage = "Opfer (S02/E14) (klare Sprache)";

    private static readonly string[] AllTitles = [Regular, English, Original, AudioDescription, SignLanguage, ClearLanguage];

    private readonly DirectoryInfo _library = Directory.CreateTempSubdirectory("duplicate-versions");
    private readonly SubscriptionProcessor _processor;
    private string[] _titles = AllTitles;

    public DuplicateDetectionVersionTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(new PluginConfiguration());
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(new PluginConfiguration());

        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new QueryResultDto
            {
                QueryInfo = new QueryInfoDto { TotalResults = _titles.Length },
                Groups = _titles.Select(CreateItem).Select(ResultGroupDto.FromSingleVersion).ToList(),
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

    [Theory]
    [InlineData("S02E14 - Opfer.mkv", Regular)]
    [InlineData("S02E14 - Opfer.eng.mka", English)]
    [InlineData("S02E14 - Opfer.eng.mkv", English)]
    [InlineData("S02E14 - Opfer.und.mka", Original)]
    [InlineData("S02E14 - Opfer [AD].deu.mka", AudioDescription)]
    [InlineData("S02E14 - Opfer [DGS].mkv", SignLanguage)]
    [InlineData("S02E14 - Opfer [KS].deu.mka", ClearLanguage)]
    [InlineData("S02E14.mp4", Regular)] // not from the plugin
    [InlineData("Opfer - S02E14.de.mkv", Regular)]
    [InlineData("Opfer - S02E14.EN.mkv", English)]
    [InlineData("Opfer - S02E14 (OV).web.mkv", Original)]
    [InlineData("S02E14 - Opfer.sd.mkv", Regular)] // resolution, not Sindhi
    [InlineData("S02E14 - Opfer.hr.mkv", Regular)] // Hessischer Rundfunk, not Croatian
    [InlineData("S02E14.Wer.ist.da.mkv", Regular)] // not Danish
    public async Task GetJobsForSubscriptionAsync_ShouldOnlySkipTheVersionThatExists(string existingFile, string expectedSkipped)
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Combine(_library.FullName, existingFile), string.Empty);

        // Act
        var titles = (await GetFilesAsync(new Subscription())).Keys;

        // Assert
        Assert.Equal(AllTitles.Except([expectedSkipped]), titles);
    }

    [Theory]
    [InlineData("S02E14 - Opfer.sv.mka")] // from before the code was normalized
    [InlineData("S02E14 - Opfer.swe.mka")]
    public async Task GetJobsForSubscriptionAsync_ShouldFindTheOriginalVersion_HoweverItsLanguageIsWritten(string existingFile)
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Combine(_library.FullName, existingFile), string.Empty);

        foreach (var language in new[] { "sv", "swe" })
        {
            // Act
            var titles = (await GetFilesAsync(new Subscription { Metadata = new MetadataSettings { OriginalLanguage = language } })).Keys;

            // Assert
            Assert.Equal(AllTitles.Except([Original]), titles);
        }
    }

    /// <summary>
    /// Every two-letter code a user can enter, and the bibliographic three-letter ones. A file the plugin
    /// does not recognize as foreign counts as the German episode, which is then never downloaded.
    /// </summary>
    [Fact]
    public async Task ScanDirectory_ShouldNotTakeItsOwnForeignFileForTheGermanEpisode_InAnyLanguage()
    {
        // Arrange
        var codes = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Select(culture => culture.Name)
            .Where(name => name.Length == 2 && name != "de")
            .Concat(["ice", "per", "rum", "slo", "wel", "gre", "cze", "dut", "fre", "chi"])
            .ToList();
        var problems = new List<string>();

        foreach (var code in codes)
        {
            foreach (var download in new DownloadSettings[] { new(), new() { DownloadFullVideoForSecondaryAudio = true }, new() { UseStreamingUrlFiles = true } })
            {
                var settings = new Subscription { Metadata = new MetadataSettings { OriginalLanguage = code }, Download = download };
                var path = (await GetFilesAsync(settings))[Original];
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, string.Empty);

                // Act
                var missing = (await GetFilesAsync(settings)).Keys;

                if (!missing.Contains(Regular) || missing.Contains(Original))
                {
                    problems.Add($"{code}: {Path.GetFileName(path)}");
                }

                File.Delete(path);
            }
        }

        // Assert
        Assert.True(codes.Count > 100, "Expected the languages of the ICU library.");
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("S02E14 - Opfer.is.mka")]
    [InlineData("S02E14 - Opfer.is.strm")]
    public async Task GetJobsForSubscriptionAsync_ShouldStillLoadTheGermanEpisode_WithForeignFilesOfOlderVersions(string existingFile)
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Combine(_library.FullName, existingFile), string.Empty);

        // Act
        var titles = (await GetFilesAsync(new Subscription { Metadata = new MetadataSettings { OriginalLanguage = "is" } })).Keys;

        // Assert
        Assert.Equal(AllTitles.Except([Original]), titles);
    }

    public static TheoryData<string, Subscription> Settings() => new()
    {
        { "default", new Subscription() },
        { "strm", new Subscription { Download = new DownloadSettings { UseStreamingUrlFiles = true } } },
        { "full video for all versions", new Subscription { Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } } },
        { "original title", new Subscription { Metadata = new MetadataSettings { KeepOriginalTitle = true } } },
        { "original language", new Subscription { Metadata = new MetadataSettings { OriginalLanguage = "swe" } } },
        { "original language with two letters", new Subscription { Metadata = new MetadataSettings { OriginalLanguage = "sv" } } },
        { "original language in capitals", new Subscription { Metadata = new MetadataSettings { OriginalLanguage = " SWE " } } },
        { "original title and language", new Subscription { Metadata = new MetadataSettings { KeepOriginalTitle = true, OriginalLanguage = "swe" } } },
    };

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task GetJobsForSubscriptionAsync_ShouldRecognizeItsOwnFiles_ForEveryVersion(string label, Subscription settings)
    {
        // Arrange
        var files = await GetFilesAsync(settings);
        Assert.Equal(AllTitles, files.Keys);

        foreach (var (title, path) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, string.Empty);

            // Act
            var missing = (await GetFilesAsync(settings)).Keys;

            // Assert
            Assert.True(AllTitles.Except([title]).SequenceEqual(missing), $"{label}: '{Path.GetFileName(path)}' leaves {string.Join(", ", missing)}");
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldRecognizeItsOwnFiles_WithAbsoluteNumbers()
    {
        // Arrange: the last three share their numbers with others
        _titles =
        [
            "Folge 5: Das Fest vom Ölwunder",
            "Folge 1121: Weil Weihnachten ist?",
            "Folge 1121: Weil Weihnachten ist? (Audiodeskription)",
            "12. Der Wassergeist (2)",
            "Ostwind - Aris Ankunft (4)",
            "Die Heimkehr (4)",
            "Alle Jahre wieder (1963)",
            "Schafkopfrennen (1963)",
        ];
        var settings = new Subscription { Metadata = new MetadataSettings { FileNameSuffix = " - Die Brücke" } };
        var files = await GetFilesAsync(settings);
        Assert.Equal(_titles, files.Keys);
        Assert.Equal("1121 - Weil Weihnachten ist_ - Die Brücke.mkv", Path.GetFileName(files["Folge 1121: Weil Weihnachten ist?"]));

        foreach (var (title, path) in files)
        {
            await File.WriteAllTextAsync(path, string.Empty);

            // Act
            var missing = (await GetFilesAsync(settings)).Keys;

            // Assert
            Assert.Equal(_titles.Except([title]), missing);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Folge 448: Ungeduld (S11/E28)", "Interview zu Folge 448 _Ungeduld_ mit Jakob.mkv")]
    [InlineData("Folge 448: Ungeduld (S11/E28)", "448 - Interview zu _Ungeduld_ mit Jakob.mkv")] // its name in older versions
    [InlineData("Folge 461: Miteinander", "Behind the Scenes zu Folge 461 _Miteinander_.mkv")]
    [InlineData("Folge 9 - Es ist wie es ist", "Rückblick Folge 9 - Es ist wie es ist.mkv")]
    [InlineData("Folge 59 - Unterwegs zu Hause", "Rückblick_ Folge 59 - Unterwegs zu Hause.mkv")]
    [InlineData("Folge 82 - Der Unbestechliche", "Making-of Folge 82 - Der Unbestechliche.mkv")]
    [InlineData("Folge 1746 \"Zum letzten Mal\"", "Vorschau Folge 1746 _Zum letzten Mal_.mkv")]
    [InlineData("Folge 82: Der Unbestechliche", "Making-of Folge 82_ Der Unbestechliche.mkv")]
    [InlineData("Folge 2: Ein neuer Tag", "Behind the Scenes zu Folge 446 _Vorurteil_ (2).mkv")]
    [InlineData("Folge 446: Vorurteil", "Behind the Scenes zu Folge 446 _Vorurteil_ (2).mkv")]
    [InlineData("Folge 1: Schweres Erbe", "Outtakes _ Folge 1_ Schweres Erbe.mkv")]
    [InlineData("Folge 1: Schweres Erbe", "Outtakes_ Folge 1.mkv")]
    [InlineData("Folge 1: Willkommen im Schloss", "Schloss Einstein_ Outtakes (1).mkv")]
    [InlineData("Der Anfang (S01/E02)", "Trailer_ Der Anfang (S01_E02).mkv")]
    [InlineData("Folge 17", "Trailer_ Folge 17.mkv")]
    [InlineData("Folge 12", "Interview_ Der Anfang (12).mkv")]
    [InlineData("Folge 12", "Outtakes_ Wenn's mal schief geht (12).mkv")]
    [InlineData("Highlights (S2026/E06)", "Sailing To The Games 2026_ Folge 6, Highlights.mkv")]
    public async Task GetJobsForSubscriptionAsync_ShouldDownloadTheEpisode_WhenOnlyAVideoAboutItExists(string episode, string existingFile)
    {
        // Arrange: saved with the original title
        _titles = [episode];
        await File.WriteAllTextAsync(Path.Combine(_library.FullName, existingFile), string.Empty);

        // Act
        var files = await GetFilesAsync(new Subscription());

        // Assert
        Assert.Equal(_titles, files.Keys);
    }

    [Theory]
    [InlineData("Folge 9 - Es ist wie es ist", "Rückblick Folge 9 - Es ist wie es ist", "Folge 9 - Es ist wie es ist.mkv")]
    [InlineData("Folge 82: Der Unbestechliche", "Making-of Folge 82: Der Unbestechliche", "Folge 82_ Der Unbestechliche.mkv")] // no colons in file names
    [InlineData("Folge 1: Schweres Erbe", "Outtakes | Folge 1: Schweres Erbe", "Folge 1_ Schweres Erbe.mkv")]
    public async Task GetJobsForSubscriptionAsync_ShouldStillSkipTheEpisode_WhenItExistsWithItsOriginalTitle(string episode, string videoAboutIt, string existingFile)
    {
        // Arrange
        _titles = [episode, videoAboutIt];
        await File.WriteAllTextAsync(Path.Combine(_library.FullName, existingFile), string.Empty);

        // Act
        var files = await GetFilesAsync(new Subscription());

        // Assert
        Assert.Equal([videoAboutIt], files.Keys);
    }

    /// <summary>
    /// With the original title in the file name, "_" stands for every character that is not allowed there. A file
    /// has to be read like the title it was saved with.
    /// </summary>
    [Theory]
    [InlineData("Der Anfang (S01/E02)")]
    [InlineData("Der Anfang (S01/E02) (Audiodeskription)")]
    [InlineData("Audiodeskription: Der Anfang (S01/E02)")]
    [InlineData("Gebärdensprache: Der Anfang (S01/E02)")]
    [InlineData("Der Anfang (Staffel 1, Folge 2): Klare Sprache")]
    [InlineData("Folge 82: Der Unbestechliche")]
    [InlineData("Sailing To The Games 2026: Folge 6, Highlights")]
    public async Task GetJobsForSubscriptionAsync_ShouldRecognizeItsOwnFile_WithTheOriginalTitle(string title)
    {
        // Arrange: the regular version of the same episode is listed, too
        var regular = title.Replace(" (Audiodeskription)", string.Empty, StringComparison.Ordinal)
            .Replace("Audiodeskription: ", string.Empty, StringComparison.Ordinal)
            .Replace("Gebärdensprache: ", string.Empty, StringComparison.Ordinal)
            .Replace(": Klare Sprache", string.Empty, StringComparison.Ordinal);
        _titles = new[] { title, regular }.Distinct().ToArray();
        var settings = new Subscription { Metadata = new MetadataSettings { KeepOriginalTitle = true } };
        var path = Path.Combine(_library.FullName, string.Join('_', title.Split(':', '/', '"', '|')) + ".mkv");
        await File.WriteAllTextAsync(path, string.Empty);

        // Act
        var files = await GetFilesAsync(settings);

        // Assert
        Assert.Equal(_titles.Except([title]), files.Keys);
    }

    // Title of the entry -> file it is saved to.
    private async Task<Dictionary<string, string>> GetFilesAsync(Subscription settings)
    {
        var subscription = settings with
        {
            Name = "Die Brücke",
            Download = settings.Download with { DownloadPath = _library.FullName, EnhancedDuplicateDetection = true },
            Accessibility = new AccessibilitySettings { AllowAudioDescription = true, AllowSignLanguage = true, AllowClearLanguage = true },
        };
        var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);
        return jobs.ToDictionary(job => job.ItemId, job => Assert.Single(job.DownloadItems).DestinationPath);
    }

    private static ResultItemDto CreateItem(string title) => new()
    {
        Id = title,
        Channel = "ZDF",
        Topic = "Die Brücke",
        Title = title,
        Description = string.Empty,
        WebsiteUrl = string.Empty,
        VideoUrls = [new VideoUrlDto { Url = "https://zdf.de/video.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
