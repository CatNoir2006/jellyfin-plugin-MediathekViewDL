using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadPlannerTests
{
    private static readonly SeriesSettings _extras = new() { TreatNonEpisodesAsExtras = true };
    private static readonly AccessibilitySettings _allVersions = new() { AllowAudioDescription = true, AllowSignLanguage = true, AllowClearLanguage = true };

    private readonly EnrichmentService _enrichmentService = EnrichmentTestHelper.CreateService(new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()));

    public static TheoryData<string, Subscription, SkipReason?> SkipReasons => new()
    {
        { "Zerrissen (S02/E05)", new Subscription(), null },
        { "Zerrissen (S02/E05)", new Subscription { Search = new SearchSettings { BroadcastWeekdays = [DayOfWeek.Monday] } }, SkipReason.Weekday },
        { "Zerrissen (S02/E05)", new Subscription { Search = new SearchSettings { BroadcastWeekdays = [DayOfWeek.Thursday] } }, null },
        { "Zerrissen (Audiodeskription)", new Subscription(), SkipReason.AudioDescription },
        { "Zerrissen (Gebärdensprache)", new Subscription(), SkipReason.SignLanguage },
        { "Zerrissen (klare Sprache)", new Subscription(), SkipReason.ClearLanguage },
        { "Zerrissen (Audiodeskription)", new Subscription { Accessibility = _allVersions }, null },
        { "Zerrissen (Gebärdensprache)", new Subscription { Accessibility = _allVersions }, null },
        { "Zerrissen (klare Sprache)", new Subscription { Accessibility = _allVersions }, null },
        { "Zerrissen (Englisch)", new Subscription(), null },
        { "Zerrissen (Englisch)", new Subscription { Download = new DownloadSettings { SelectedAudioLanguages = { "deu" } } }, SkipReason.Language },
        { "Zerrissen (OV)", new Subscription { Download = new DownloadSettings { SelectedAudioLanguages = { "swe" } }, Metadata = new MetadataSettings { OriginalLanguage = "sv" } }, null },

        // only episodes
        { "Zerrissen", new Subscription { Series = new SeriesSettings { EnforceSeriesParsing = true } }, SkipReason.NoEpisode },
        { "Folge 5: Zerrissen", new Subscription { Series = new SeriesSettings { EnforceSeriesParsing = true } }, null },
        { "Zerrissen", new Subscription { Series = _extras with { EnforceSeriesParsing = true } }, null },
        { "Zerrissen", new Subscription { Series = new SeriesSettings { EnforceSeriesParsing = true }, Metadata = new MetadataSettings { AppendDateToTitle = true } }, null },

        // the switches for the extras only count if extras are wanted at all
        { "Trailer: Zerrissen", new Subscription { Series = _extras with { SaveTrailers = false } }, SkipReason.Trailer },
        { "Trailer: Zerrissen", new Subscription { Series = new SeriesSettings { SaveTrailers = false } }, null },
        { "Interview zu Folge 5", new Subscription { Series = _extras with { SaveInterviews = false } }, SkipReason.Interview },
        { "Interview zu Folge 5", new Subscription { Series = new SeriesSettings { SaveInterviews = false } }, null },
        { "Das Interview (S01/E05)", new Subscription { Series = _extras with { SaveInterviews = false } }, null },
        { "Zerrissen", new Subscription { Series = _extras with { SaveGenericExtras = false } }, SkipReason.Extra },
        { "Zerrissen", new Subscription { Series = new SeriesSettings { SaveGenericExtras = false } }, null },
        { "Trailer: Zerrissen", new Subscription { Series = _extras with { SaveInterviews = false, SaveGenericExtras = false } }, null },
        { "Interview zu Folge 5", new Subscription { Series = _extras with { SaveTrailers = false, SaveGenericExtras = false } }, null },
        { "Zerrissen", new Subscription { Series = _extras with { SaveTrailers = false, SaveInterviews = false } }, null },
        { "Zerrissen (S02/E05)", new Subscription { Series = _extras with { SaveTrailers = false, SaveInterviews = false, SaveGenericExtras = false } }, null },
    };

    [Theory]
    [MemberData(nameof(SkipReasons))]
    public async Task Plan_ShouldSayWhyAVersionIsSkipped(string title, Subscription subscription, SkipReason? expectedReason)
    {
        // Arrange
        var entry = CreateEntry(title);

        // Act
        var plan = DownloadPlanner.Plan(await EnrichAsync(entry), subscription);

        // Assert
        if (expectedReason is null)
        {
            Assert.Same(entry, Assert.Single(plan.Versions).Entry);
            Assert.Empty(plan.Skipped);
            return;
        }

        Assert.Empty(plan.Versions);
        var skipped = Assert.Single(plan.Skipped);
        Assert.Same(entry, skipped.Entry);
        Assert.Equal(expectedReason, skipped.Reason);
        Assert.NotEmpty(skipped.Text);
    }

    [Fact]
    public void Plan_ShouldSkipAVersionWithoutATitle()
    {
        // Arrange
        var entry = CreateEntry("Zerrissen");
        var group = new EnrichedGroup { Episode = EpisodeFacts.Empty, Versions = [new EnrichedVersion(entry, VersionFacts.Empty)] };

        // Act
        var plan = DownloadPlanner.Plan(group, new Subscription());

        // Assert
        Assert.Equal(SkipReason.NoTitle, Assert.Single(plan.Skipped).Reason);
    }

    [Theory]
    [InlineData("Zerrissen (S02/E05)", PlanKind.Episode, PlanKind.Episode)]
    [InlineData("Das Interview (S01/E05)", PlanKind.Episode, PlanKind.Episode)]
    [InlineData("Trailer: Zerrissen (S02/E05)", PlanKind.Movie, PlanKind.Trailer)]
    [InlineData("Interview zu Folge 5", PlanKind.Movie, PlanKind.Interview)]
    [InlineData("Zerrissen", PlanKind.Movie, PlanKind.Extra)]
    public async Task Plan_ShouldDecideWhatAVideoIs(string title, PlanKind expected, PlanKind expectedWithExtras)
    {
        // Arrange
        var group = await EnrichAsync(CreateEntry(title));

        // Act
        var plan = GetPlan(group, new Subscription());
        var planWithExtras = GetPlan(group, new Subscription { Series = _extras });

        // Assert
        Assert.Equal((expected, expectedWithExtras), (plan.Kind, planWithExtras.Kind));
    }

    [Theory]
    [InlineData("Zerrissen (S02/E05)", FileType.Video, FileType.Video, FileType.Video)]
    [InlineData("Zerrissen (S02/E05) (Englisch)", FileType.Audio, FileType.Video, FileType.Audio)]
    [InlineData("Zerrissen (S02/E05) (OV)", FileType.Audio, FileType.Video, FileType.Audio)]
    [InlineData("Zerrissen (S02/E05) (Audiodeskription)", FileType.Audio, FileType.Video, FileType.Audio)]
    [InlineData("Zerrissen (S02/E05) (klare Sprache)", FileType.Audio, FileType.Video, FileType.Audio)]
    [InlineData("Zerrissen (S02/E05) (Gebärdensprache)", FileType.Video, FileType.Video, FileType.Video)]
    [InlineData("Zerrissen (S02/E05) (Audiodeskription) (Gebärdensprache)", FileType.Video, FileType.Video, FileType.Video)]
    [InlineData("Trailer: Zerrissen", FileType.Video, FileType.Video, FileType.Strm)]
    public async Task Plan_ShouldTakeTheVideoFromTheMainVersionOnly(string title, FileType expected, FileType expectedWithFullVideos, FileType expectedWithLinkedExtras)
    {
        // Arrange
        var group = await EnrichAsync(CreateEntry(title));
        Subscription[] subscriptions =
        [
            new() { Accessibility = _allVersions },
            new() { Accessibility = _allVersions, Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } },
            new() { Accessibility = _allVersions, Series = _extras with { SaveExtrasAsStrm = true } },
            new() { Accessibility = _allVersions, Download = new DownloadSettings { UseStreamingUrlFiles = true } },
            new() { Accessibility = _allVersions, Series = new SeriesSettings { SaveExtrasAsStrm = true } }, // no extras wanted
        ];

        // Act
        var types = subscriptions.Select(subscription => GetPlan(group, subscription).FileType);

        // Assert
        Assert.Equal([expected, expectedWithFullVideos, expectedWithLinkedExtras, FileType.Strm, expected], types);
    }

    [Fact]
    public async Task Plan_ShouldApplyTheRulesForTheTitle()
    {
        // Arrange
        var group = await EnrichAsync(CreateEntry("Tatort: Zerrissen - Der Krimi (S02/E05)"));
        var metadata = new MetadataSettings { CreateNfo = true, TitleRemovals = "Der Krimi", FileNameSuffix = " - Kiel" };

        // Act
        var plan = GetPlan(group, new Subscription { Name = "Tatort", Metadata = metadata });
        var numbered = GetPlan(group, new Subscription { Name = "Tatort", Metadata = metadata with { ThreeDigitEpisodeNumbers = true, AppendDateToTitle = true } });
        var original = GetPlan(group, new Subscription { Name = "Tatort", Metadata = metadata with { KeepOriginalTitle = true } });
        var withoutNfo = GetPlan(group, new Subscription { Name = "Tatort", Metadata = metadata with { CreateNfo = false } });

        // Assert
        Assert.Equal(("Zerrissen - Der Krimi", "Zerrissen - Der Krimi - Kiel", "Zerrissen", "S02E05", 2), (plan.Title, plan.FileTitle, plan.NfoTitle, plan.FileNumber, plan.SeasonFolder));
        Assert.Equal(("Zerrissen - Der Krimi - 2026-12-17", "S02E005"), (numbered.Title, numbered.FileNumber));

        // The original title keeps everything and stands alone, but the numbers are still known.
        const string title = "Tatort: Zerrissen - Der Krimi (S02/E05)";
        Assert.Equal((title, title + " - Kiel", title, null, null), (original.Title, original.FileTitle, original.NfoTitle, original.FileNumber, original.SeasonFolder));
        Assert.Equal((2, 5), (original.SeasonNumber, original.EpisodeNumber));

        // Jellyfin finds the title in the video, too.
        Assert.Equal((null, "Zerrissen", "Zerrissen - Der Krimi"), (withoutNfo.NfoTitle, withoutNfo.ShownTitle, withoutNfo.Title));
        Assert.Equal((plan.NfoTitle, original.NfoTitle), (plan.ShownTitle, original.ShownTitle));
    }

    [Theory]
    [InlineData("Nachrichten", "Nachrichten - 2026-12-17 20-15")]
    [InlineData("Nachrichten 2026-12-17", "Nachrichten 2026-12-17 - 20-15")]
    [InlineData("Nachrichten 2026-12-17 20-15", "Nachrichten 2026-12-17 20-15")]
    public async Task Plan_ShouldNotRepeatTheAirTime(string title, string expectedTitle)
    {
        // Arrange
        var group = await EnrichAsync(CreateEntry(title));

        // Act
        var plan = GetPlan(group, new Subscription { Metadata = new MetadataSettings { AppendDateToTitle = true, AppendTimeToTitle = true } });

        // Assert
        Assert.Equal(expectedTitle, plan.Title);
    }

    [Fact]
    public async Task Plan_ShouldNotNumberAFileThatIsNoEpisode()
    {
        // Arrange: MediathekView could number an extra, too
        var group = Assert.Single(await _enrichmentService.EnrichAsync(
            new ResultGroupDto { SeasonNumber = 2, EpisodeNumber = 5, Type = ResultGroupType.Extra, Versions = [CreateEntry("Hinter den Kulissen")] },
            "Tatort",
            CancellationToken.None));

        // Act
        var plan = GetPlan(group, new Subscription { Series = _extras });

        // Assert
        Assert.Null(plan.FileNumber);
        Assert.Equal((PlanKind.Extra, 2, 5), (plan.Kind, plan.SeasonNumber, plan.EpisodeNumber));
    }

    [Fact]
    public async Task Plan_ShouldPlanTheVersionsOfAGroupOnTheirOwn()
    {
        // Arrange: only the first version names the season
        var german = CreateEntry("Zerrissen (S02/E05)");
        var english = CreateEntry("Zerrissen (Englisch)");
        var audioDescription = CreateEntry("Zerrissen (Audiodeskription)");
        var group = await EnrichAsync(german, english, audioDescription);

        // Act
        var plan = DownloadPlanner.Plan(group, new Subscription { Name = "Tatort" });

        // Assert
        Assert.Equal(group.Key, plan.Key);
        Assert.Equal([(german, "S02E05", "deu", FileType.Video), (english, "S02E05", "eng", FileType.Audio)], plan.Versions.Select(v => (v.Entry, v.Plan.FileNumber!, v.Plan.Language, v.Plan.FileType)));
        Assert.Same(audioDescription, Assert.Single(plan.Skipped).Entry);
    }

    [Theory]
    [InlineData("Zerrissen (OmU)", "", FileType.Video, true)]
    [InlineData("Zerrissen (Englisch)", "Ein anderer Film", FileType.Video, true)]
    [InlineData("Zerrissen (Englisch)", "Zerrissen", FileType.Audio, false)]
    [InlineData("Torn (S02/E05) (Englisch)", "Zerrissen (S02/E05)", FileType.Audio, false)] // the number is enough
    [InlineData("Zerrissen (Englisch)", "Zerrissen (Audiodeskription)", FileType.Video, true)] // not wanted, and without a picture
    [InlineData("Zerrissen (Englisch)", "Zerrissen (Gebärdensprache)", FileType.Video, true)]
    public async Task Plan_ShouldTakeTheWholeOriginal_WhenThereIsNoGermanVersion(string title, string other, FileType expected, bool isMainVideo)
    {
        // Arrange: MediathekView has an entry for every version
        var group = await EnrichAsync(CreateEntry(title));
        EnrichedGroup[] search = other.Length == 0 ? [group] : [group, await EnrichAsync(CreateEntry(other))];

        // Act
        var plan = Assert.Single(DownloadPlanner.Plan(group, new Subscription { Name = "Tatort" }, DownloadPlanner.FindGerman(search)).Versions).Plan;

        // Assert
        Assert.Equal((expected, isMainVideo), (plan.FileType, plan.IsMainVideo));
    }

    [Theory]
    [InlineData("Zerrissen (S02/E05) (Englisch) (Audiodeskription)", PlanKind.Episode)]
    [InlineData("Trailer: Zerrissen", PlanKind.Movie)]
    [InlineData("Interview zu Folge 5", PlanKind.Movie)]
    public async Task PlanManualDownload_ShouldKeepWhatIsKnown_AndAlwaysTakeTheVideo(string title, PlanKind expectedKind)
    {
        // Arrange
        var videoInfo = await _enrichmentService.DescribeSingleItemAsync(CreateEntry(title), CancellationToken.None);
        Assert.NotNull(videoInfo);

        // Act
        var plan = DownloadPlanner.PlanManualDownload(videoInfo);

        // Assert
        Assert.Equal(videoInfo, plan.ToVideoInfo());
        Assert.Equal((expectedKind, "Tatort", FileType.Video), (plan.Kind, plan.SeriesName, plan.FileType));
    }

    // Next to a German version
    private static DownloadPlan GetPlan(EnrichedGroup group, Subscription subscription) => Assert.Single(DownloadPlanner.Plan(group, subscription, _ => true).Versions).Plan;

    private async Task<EnrichedGroup> EnrichAsync(params ResultItemDto[] entries) =>
        Assert.Single(await _enrichmentService.EnrichAsync(new ResultGroupDto { Versions = entries }, "Tatort", CancellationToken.None));

    // Thursday, 17 December 2026
    private static ResultItemDto CreateEntry(string title) => new()
    {
        Id = title,
        Channel = "ARD",
        Topic = "Tatort",
        Title = title,
        Description = string.Empty,
        Timestamp = new DateTimeOffset(2026, 12, 17, 19, 15, 0, TimeSpan.Zero),
        VideoUrls = [],
        SubtitleUrls = [new MediathekView.Api.Models.ResourceItem.SubtitleUrlDto { Url = "https://example.org/sub.vtt", Type = SubtitleType.WEBVTT }],
        ExternalIds = [],
    };
}
