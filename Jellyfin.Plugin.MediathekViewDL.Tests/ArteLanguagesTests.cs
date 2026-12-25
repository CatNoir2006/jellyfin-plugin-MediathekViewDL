using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// The versions of an arte programme, which MediathekView lists as entries of their own.
/// </summary>
public class ArteLanguagesTests
{
    private const string Subtitled = " (Originalversion mit Untertitel)";
    private readonly Mock<IMediathekViewApiClient> _apiClientMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly SubscriptionProcessor _processor;
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Beforeigners" };

    public ArteLanguagesTests()
    {
        var settings = new PluginConfiguration { Paths = { DefaultDownloadPath = "/abo" } };
        var configuration = Mock.Of<IConfigurationProvider>(provider => provider.Configuration == settings && provider.ConfigurationOrNull == settings);
        _processor = SubscriptionProcessorFactory.Create(
            _apiClientMock.Object,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            configuration,
            history: _historyMock.Object);
    }

    [Theory]
    [InlineData("VO-STF fr;VF-STF fr;VO-STE[POL] pl;VA-STA de", "", "VF-STF Audio, VA-STA Video, VO-STF Audio")]
    [InlineData("VO-STE[POL] pl;VO-STF fr;VO-STA de", "", "VO-STA Video")] // German subtitles are best
    [InlineData("VO-STE[POL] pl;VO-STF fr;VO-STE[ITA] it", "deu,fra,und", "VO-STF Video")] // then those the subscription wants
    [InlineData("VO-STE[POL] pl;VO-STF fr;VO-STE[ITA] it", "", "VO-STF Video")] // then the French page
    [InlineData("VOF fr;VOF-STA de;VE[ESP] es", "", "VE[ESP] Audio, VOF-STA Video")]
    [InlineData("VOF fr;VE[ESP] es", "spa,fra", "VOF Audio, VE[ESP] Video")]
    [InlineData("VO-STF fr;VF-STF fr", "", "VO-STF Audio, VF-STF Video")] // dubbed before an unknown language
    [InlineData("VO-STF fr;VF-STF fr", "und,fra", "VO-STF Video, VF-STF Audio")] // unless the original is wanted more
    [InlineData("VF-STF fr;VA-STA de", "fra", "VF-STF Video")] // German is not wanted
    [InlineData("VOF fr;VOF-STA de", "fr", "VOF Video")] // and neither are German subtitles
    [InlineData("VOF fr;VE[ESP]-STE[ESP] es", "spa,fra", "VOF Audio, VE[ESP]-STE[ESP] Video")]
    [InlineData("VOF-STA de;VE[ESP] es", "spa,deu", "VE[ESP] Video")]
    [InlineData("VO-STA de;VF fr", "fra,und", "VO-STA Audio, VF Video")]
    [InlineData("VO-STA de;VF fr", "deu,fra,und", "VO-STA Audio, VF Video")] // the order of the list counts more than the subtitles
    [InlineData("VOF fr;VE[ESP] es", "es,fr", "VOF Audio, VE[ESP] Video")]
    [InlineData("VE[ANG] en;VOF fr", "und,eng", "VE[ANG] Audio, VOF Video")] // the original, whatever its language is
    [InlineData("VO de;VO-STA de", "", "VO-STA Video")] // in a playlist, the subtitles are no part of the picture
    [InlineData("VA-STA de;VOF fr;VE[ESP] es", "deu,und", "VA-STA Video, VOF Audio")] // the original, in a language arte names
    [InlineData("VA-STA de;VF fr;VO-STF fr", "deu,und", "VA-STA Video, VO-STF Audio")]
    [InlineData("VFAUD fr;VF fr", "", "VFAUD Audio, VF Video")] // the audio description only adds its sound
    [InlineData("VFAUD fr", "", "VFAUD Audio")]
    [InlineData("VOA de;VOA-STF de;VF fr", "", "VOA Video, VF Audio")]
    [InlineData("VOA-STA de;VF fr", "fra,und", "VF Video, VOA-STA Audio")] // German is only there as the original
    [InlineData("VOA-STA de;VF fr", "fra,deu", "VF Audio, VOA-STA Video")] // here it is wanted, and its picture is best
    [InlineData("VO de;VO-STA de", "und", "VO-STA Video")] // "und" is no language to read
    [InlineData("VO de;VO-STA de", "eng,und", "VO Video")]
    [InlineData("VO-STF fr;VO-STA de", "fra,deu,und", "VO-STA Video")] // whoever wants German reads German
    public async Task GetEligibleItemsAsync_ShouldTakeOnePictureAndEverySoundtrackOnce(string listed, string languages, string expected)
    {
        // Arrange
        SetEntries(listed);
        _subscription.Accessibility = new AccessibilitySettings { AllowAudioDescription = true };
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _subscription.Download.SelectedAudioLanguages.Add(language);
        }

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal(expected.Split(", ").Order(), files.Order());
    }

    [Theory]
    [InlineData(2919, 2919, "Audio")]
    [InlineData(2919, 2920, "Audio")]
    [InlineData(2919, 2921, "Video")]
    [InlineData(2924, 2919, "Video")]
    [InlineData(2919, 0, "Audio")] // unknown
    [InlineData(0, 2919, "Audio")]
    public async Task GetEligibleItemsAsync_ShouldTakeThePictureToo_WhenALanguageHasItsOwnCut(int germanSeconds, int frenchSeconds, string expected)
    {
        // Arrange
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(
            CreateEntry("VF-STF", "fr", "Beforeigners", "beforeigners") with { Duration = TimeSpan.FromSeconds(frenchSeconds) },
            CreateEntry("VA-STA", "de", "Beforeigners", "beforeigners") with { Duration = TimeSpan.FromSeconds(germanSeconds) }));

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal([$"VF-STF {expected}", "VA-STA Video"], files.OrderDescending());
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotTakeASoundtrackAgain_WhenAnotherLanguagePageFollowsLater()
    {
        // Arrange: the Italian page came two months after the French one
        SetEntries("VO-STF fr;VA-STA de;VO-STE[ITA] it");
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, "VO-STF", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);
        _historyMock.Setup(x => x.ContainsAsync(_subscription.Id, "VA-STA", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Empty(files);
    }

    [Theory]
    [InlineData("VF-STF fr;VA-STA de;VO-STF fr", "", ".mkv .deu.vtt; .fra.mka .fra.vtt; .und.mka .und.fra.vtt")]
    [InlineData("VF-STF fr;VO-STF fr", "", ".mkv .fra.vtt; .und.mka .und.fra.vtt")] // no German version, so the French video is the main one
    [InlineData("VO-STA de;VF fr;VFAUD fr", "", ".mkv .deu.vtt; .fra.mka; .[AD].fra.mka")]
    [InlineData("VOA-STA de;VF fr", "fra,und", ".mkv; .deu.mka .deu.vtt")]
    public async Task GetJobsForSubscriptionAsync_ShouldNameEverythingAfterTheVideo(string listed, string languages, string expected)
    {
        // Arrange: Jellyfin only finds files whose name begins with that of the video
        SetEntries(listed);
        _subscription.Accessibility = new AccessibilitySettings { AllowAudioDescription = true };
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _subscription.Download.SelectedAudioLanguages.Add(language);
        }

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, true, CancellationToken.None);

        // Assert
        var files = jobs.Select(job => string.Join(' ', job.DownloadItems.Select(item => Path.GetFileName(item.DestinationPath)))).ToList();
        var name = files[0][..files[0].IndexOf(')', StringComparison.Ordinal)] + ")";
        Assert.Equal(expected.Split("; ").Order(), files.Select(file => file.Replace(name, string.Empty, StringComparison.Ordinal)).Order());
    }

    [Theory]
    [InlineData("", ".fra.mkv, .mkv")]
    [InlineData("fra,und", ".deu.mkv, .mkv")]
    public async Task GetJobsForSubscriptionAsync_ShouldNameEveryPictureDifferently(string languages, string expected)
    {
        // Arrange: both versions have a cut of their own
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _subscription.Download.SelectedAudioLanguages.Add(language);
        }

        SetAnswer(
            CreateEntry("VF", "fr", "Nieto", "nieto") with { Duration = TimeSpan.FromSeconds(3000) },
            CreateEntry("VOA", "de", "Nieto", "nieto") with { Duration = TimeSpan.FromSeconds(3100) });

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, true, CancellationToken.None);

        // Assert
        Assert.Equal(expected, string.Join(", ", jobs.Select(job => Path.GetFileName(job.DownloadItems.Single().DestinationPath)["Nieto".Length..]).Order()));
    }

    [Theory]
    [InlineData(true, false, "Die Otter (mit Untertitel)|Les loutres", "Die Otter (mit Untertitel)")] // the only German title
    [InlineData(true, false, "Die Otter (Originalversion mit Untertitel)|Die Otter|Les loutres", "Die Otter")]
    [InlineData(false, true, "Die Otter|Les loutres", "Die Otter - 2026-07-04")]
    public async Task GetEligibleItemsAsync_ShouldUseOneTitleAndDate_ForAllLanguages(bool keepOriginalTitle, bool appendDate, string titles, string expected)
    {
        // Arrange: the pages list it on different days
        _subscription.Metadata = new MetadataSettings { KeepOriginalTitle = keepOriginalTitle, AppendDateToTitle = appendDate };
        _subscription.Search = new SearchSettings { BroadcastWeekdays = [DayOfWeek.Saturday] };
        var codes = new[] { "VO-STA", "VA", "VF" };
        var entries = titles.Split('|');
        SetAnswer(entries.Select((title, i) => CreateEntry(codes[i + codes.Length - entries.Length], title.StartsWith("Les", StringComparison.Ordinal) ? "fr" : "de", title, "loutres") with
        {
            Timestamp = new DateTimeOffset(2026, 7, title.StartsWith("Les", StringComparison.Ordinal) ? 3 : 4, 10, 0, 0, TimeSpan.Zero),
        }).Reverse().ToArray());

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(entries.Length, versions.Count);
        Assert.All(versions, version => Assert.Equal(expected, version.Plan.Title));
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotTakeThePictureOfPlainLanguage()
    {
        // Arrange: it would be better than an original with Polish subtitles
        _subscription.Accessibility = new AccessibilitySettings { AllowClearLanguage = true };
        SetAnswer(CreateEntry("VF", "fr", "Nieto (Video in klarer Sprache)", "nieto"), CreateEntry("VO-STE[POL]", "pl", "Nieto", "nieto"));

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal(["VF Audio", "VO-STE[POL] Video"], files.Order());
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldDropANumberThatCountsThroughAllSeasons_WhenSeasonAndEpisodeAreKnown()
    {
        // Arrange
        SetAnswer(CreateEntry("VF", "fr", "Beforeigners - Saison 2 (6/6)", "beforeigners-saison-2-6-6"), CreateEntry("VA", "de", "Beforeigners - Folge 12", "beforeigners"));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.All(versions, version => Assert.Equal((2, 6, null), (version.Plan.SeasonNumber, version.Plan.EpisodeNumber, version.Plan.AbsoluteEpisodeNumber)));
    }

    [Theory]
    [InlineData("(Video in klarer Sprache)", "Audio")] // only adds its sound
    [InlineData("(Gebärdensprache)", "Video")] // the picture is another one
    public async Task GetEligibleItemsAsync_ShouldKeepAccessibleVersionsApart(string suffix, string expectedType)
    {
        // Arrange
        _subscription.Accessibility = new AccessibilitySettings { AllowClearLanguage = true, AllowSignLanguage = true };
        SetAnswer(CreateEntry("VF", "fr", "Nieto " + suffix, "nieto") with { Id = "accessible" }, CreateEntry("VF", "fr", "Nieto", "nieto"));

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal([$"VF Video", $"accessible {expectedType}"], files.Order(StringComparer.Ordinal));
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();
        Assert.Equal("VF", versions.Single(version => version.Plan.IsMainVideo).Entry.Id);
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldTakeEveryPicture_WhenTheSubscriptionWantsWholeVideos()
    {
        // Arrange
        _subscription.Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true };
        SetEntries("VF fr;VA de");

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(["VA Video True", "VF Video False"], versions.Select(version => $"{version.Entry.Id} {version.Plan.FileType} {version.Plan.IsMainVideo}").Order());
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotTakeSignLanguageForTheMainVideo()
    {
        // Arrange: it is in German, but its picture is no replacement for the normal one
        _subscription.Accessibility = new AccessibilitySettings { AllowSignLanguage = true };
        SetAnswer(CreateEntry("VA", "de", "Nieto (Gebärdensprache)", "nieto"), CreateEntry("VF", "fr", "Nieto", "nieto"));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        var french = versions.Single(version => version.Entry.Id == "VF").Plan;
        Assert.Equal((2, FileType.Video, true), (versions.Count, french.FileType, french.IsMainVideo));
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldOnlyLink_WhenTheSubscriptionWantsLinks()
    {
        // Arrange
        _subscription.Download = new DownloadSettings { UseStreamingUrlFiles = true };
        SetEntries("VF fr;VO-STF fr");

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal(["VF Strm", "VO-STF Strm"], files.Order());
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldReadTheCode_FromAnyAddress()
    {
        // Arrange
        var entry = CreateEntry("VF", "fr", "Nieto", "nieto");
        SetAnswer(entry with { VideoUrls = [new VideoUrlDto { Url = "https://example.org/low.mp4", Quality = 1 }, .. entry.VideoUrls] });

        // Act
        var version = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).SingleAsync();

        // Assert
        Assert.Equal("fra", version.Plan.Language);
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotReadCodes_OutsideOfArte()
    {
        // Arrange
        SetAnswer(CreateEntry("VF", "fr", "Nieto", "nieto") with { Channel = "ZDF", WebsiteUrl = "https://www.zdf.de/nieto" });

        // Act
        var version = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).SingleAsync();
        _subscription.Download.SelectedAudioLanguages.Add("und");
        var originals = await GetFilesAsync();

        // Assert: nobody says whether it is the original
        Assert.Equal("deu", version.Plan.Language);
        Assert.Empty(originals);
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldMergeVersions_WhoseTitlesTellDifferentRoles()
    {
        // Arrange: only the German title says that it is an interview
        SetAnswer(CreateEntry("VF", "fr", "Rencontre avec Nieto", "nieto"), CreateEntry("VA", "de", "Interview mit Nieto", "nieto"));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(["VA Video Interview mit Nieto", "VF Audio Interview mit Nieto"], versions.Select(version => $"{version.Entry.Id} {version.Plan.FileType} {version.Plan.Title}").Order());
    }

    [Theory]
    [InlineData(1080, "second")] // the first one has no video of this height
    [InlineData(480, "second")] // the second one is better
    [InlineData(2160, "")]
    public async Task GetJobsForSubscriptionAsync_ShouldTryTheOtherEntry_WhenOneHasNoFittingVideo(int minHeight, string expected)
    {
        // Arrange: MediathekView lists the same version twice
        _subscription.Download = new DownloadSettings { MinHeight = minHeight };
        var entry = CreateEntry("VA-STA", "de", "Clint Eastwood", "clint-eastwood");
        SetAnswer(entry with { Id = "first", VideoUrls = [entry.VideoUrls[0] with { Quality = 2 }] }, entry with { Id = "second" });

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(expected, string.Join(',', jobs.Select(job => job.ItemId)));
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldTryAllOtherEntries()
    {
        // Arrange
        _subscription.Download = new DownloadSettings { MinHeight = 1080 };
        var entry = CreateEntry("VA-STA", "de", "Clint Eastwood", "clint-eastwood");
        var tooSmall = entry with { VideoUrls = [entry.VideoUrls[0] with { Quality = 2 }] };
        SetAnswer(
            tooSmall with { Id = "first" },
            tooSmall with { Id = "second", VideoUrls = [tooSmall.VideoUrls[0] with { Url = entry.VideoUrls[0].Url + "?2" }] },
            CreateEntry("VA", "de", "Clint Eastwood", "clint-eastwood") with { Id = "third" });

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal("third", Assert.Single(jobs).ItemId);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldNotPutTheSoundOfAnotherCutNextToThePicture()
    {
        // Arrange: the French entry with the cut of the German one has no fitting video
        _subscription.Download = new DownloadSettings { MinHeight = 1080 };
        var french = CreateEntry("VF-STA", "de", "Nieto", "nieto") with { Duration = TimeSpan.FromSeconds(3000) };
        SetAnswer(
            CreateEntry("VA", "de", "Nieto", "nieto") with { Duration = TimeSpan.FromSeconds(3000) },
            french with { SubtitleUrls = [], VideoUrls = [french.VideoUrls[0] with { Quality = 2 }] },
            CreateEntry("VF", "fr", "Nieto", "nieto") with { Duration = TimeSpan.FromSeconds(3100) });

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(["Nieto.fra.mkv", "Nieto.mkv"], jobs.Select(job => Path.GetFileName(job.DownloadItems.Single().DestinationPath)).Order());
    }

    [Theory]
    [InlineData("VO", true)]
    [InlineData("VOAUD", false)]
    public async Task GetEligibleItemsAsync_ShouldRecognizeAnAudioDescription_ByTheCodeOnly(string code, bool expected)
    {
        // Arrange: "Ad" is a word of the title here
        SetAnswer(CreateEntry(code, "de", "Ad Infinitum - Sternenklang Festival 2026", "ad-infinitum"));

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal(expected, files.Count == 1);
    }

    [Fact]
    public async Task GetJobsForSubscriptionAsync_ShouldSaveAnAlternativeLikeTheFirstChoice()
    {
        // Arrange: the version with German subtitles is best, but its address does not fit
        _subscription.Download = new DownloadSettings { MinHeight = 1080 };
        var best = CreateEntry("VO-STA", "de", "Clint Eastwood", "clint-eastwood");
        var other = CreateEntry("VO-STF", "fr", "Clint Eastwood", "clint-eastwood");
        SetAnswer(best with { VideoUrls = [best.VideoUrls[0] with { Quality = 2 }] }, other);

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        var job = Assert.Single(jobs);
        Assert.Equal(("VO-STF", "Clint Eastwood.mkv"), (job.ItemId, Path.GetFileName(Assert.Single(job.DownloadItems).DestinationPath)));
    }

    [Theory]
    [InlineData("VOF", true)]
    [InlineData("VF", false)] // dubbed
    [InlineData("VO", true)]
    public async Task GetJobsForSubscriptionAsync_ShouldTellTheOriginalFromADubbedVersion(string code, bool expected)
    {
        // Arrange
        SetEntries($"VA de;{code} fr");

        // Act
        var jobs = await _processor.GetJobsForSubscriptionAsync(_subscription, false, CancellationToken.None);

        // Assert
        Assert.Equal(expected, jobs.Single(job => job.ItemId == code).ItemInfo.IsOriginal);
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldTakeAnEntryThatIsListedTwice()
    {
        // Arrange: a new entry moves the others to the next page while the search is running
        var entry = CreateEntry("VA-STA", "de", "Beforeigners", "beforeigners");
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(entry, entry));

        // Act
        var files = await GetFilesAsync();

        // Assert
        Assert.Equal(["VA-STA Video"], files);
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNameAllVersionsLikeTheGermanOne()
    {
        // Arrange: only the French address has season and episode, and the French title has a number that means nothing
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(
            CreateEntry("VF-STF", "fr", "Beforeigners, les revenants (12) - Saison 2 (6/6)", "beforeigners-saison-2-6-6"),
            CreateEntry("VA-STA", "de", "Beforeigners - Mörderische Zeiten", "beforeigners-moerderische-zeiten")));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(2, versions.Count);
        Assert.All(versions, version => Assert.Equal(
            ("Mörderische Zeiten", PlanKind.Episode, 2, 6, null),
            (version.Plan.Title, version.Plan.Kind, version.Plan.SeasonNumber, version.Plan.EpisodeNumber, version.Plan.AbsoluteEpisodeNumber)));
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldKeepTheGermanNumbers_WhenAnotherLanguageCountsDifferently()
    {
        // Arrange
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(
            CreateEntry("VF-STF", "fr", "Beforeigners - Saison 1 (12/12)", "beforeigners-saison-1-12-12"),
            CreateEntry("VA-STA", "de", "Beforeigners - Staffel 2 (6/6)", "beforeigners-staffel-2-6-6")));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(2, versions.Count);
        Assert.All(versions, version => Assert.Equal((2, 6), (version.Plan.SeasonNumber, version.Plan.EpisodeNumber)));
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotTakeANumberFromAForeignTitle()
    {
        // Arrange
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(
            CreateEntry("VOF", "fr", "Clair de femme (12)", "clair-de-femme"),
            CreateEntry("VA-STA", "de", "Die Liebe einer Frau", "die-liebe-einer-frau")));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(2, versions.Count);
        Assert.All(versions, version => Assert.Equal(("Die Liebe einer Frau", null), (version.Plan.Title, version.Plan.AbsoluteEpisodeNumber)));
    }

    [Fact]
    public async Task GetEligibleItemsAsync_ShouldNotNameTheEpisodeAfterTheBurnedInVersion()
    {
        // Arrange
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ReturnsAsync(Answer(
            CreateEntry("VA-STMA", "de", "Surfing Hippos (mit Untertitel)", "surfing-hippos"),
            CreateEntry("VA-STA", "de", "Surfing Hippos", "surfing-hippos"),
            CreateEntry("VF-STF", "fr", "Surfing Hippos - La plage", "surfing-hippos")));

        // Act
        var versions = await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(["VA-STA", "VF-STF"], versions.Select(version => version.Entry.Id).Order());
        Assert.All(versions, version => Assert.Equal("Surfing Hippos", version.Plan.Title));
    }

    private void SetAnswer(params ResultItemDto[] entries) => _apiClientMock
        .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(Answer(entries));

    private static QueryResultDto Answer(params ResultItemDto[] entries) => new()
    {
        QueryInfo = new QueryInfoDto { TotalResults = 1 },
        Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList(),
    };

    private static ResultItemDto CreateEntry(string code, string page, string title, string pageName) => new()
    {
        Id = code,
        Channel = $"ARTE.{page.ToUpperInvariant()}",
        Topic = "Serien",
        Title = title,
        Description = string.Empty,
        WebsiteUrl = $"https://www.arte.tv/{page}/videos/129848-012-A/{pageName}/",
        VideoUrls = [new VideoUrlDto { Url = $"https://manifest-arte.akamaized.net/api/manifest/v1/Generate/b4e381c5/{Uri.EscapeDataString(code)}/XQ+KS+CHEV1/129848-012-A.m3u8", Quality = 3 }],
        SubtitleUrls = code.Contains("-ST", StringComparison.Ordinal) ? [new SubtitleUrlDto { Url = "https://example.org/untertitel.vtt", Type = SubtitleType.WEBVTT }] : [],
        ExternalIds = [],
    };

    private void SetEntries(string listed) => _apiClientMock
        .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(Answer(listed.Split(';').Select(entry => entry.Split(' ')).Select(entry => CreateEntry(
            entry[0],
            entry[1],
            $"Beforeigners {entry[1]} (6/6)" + (entry[0].StartsWith("VO-", StringComparison.Ordinal) ? Subtitled : string.Empty),
            $"beforeigners-{entry[1]}")).ToArray()));

    private async Task<List<string>> GetFilesAsync() =>
        await _processor.GetEligibleItemsAsync(_subscription, CancellationToken.None).Select(version => $"{version.Entry.Id} {version.Plan.FileType}").ToListAsync();
}
