using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediaBrowser.Controller;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class EnrichmentTests
{
    private const string ArteUrl = "https://www.arte.tv/de/videos/127262-003-A/hungry-staffel-2-3-6/";

    private static readonly VideoParser _videoParser = new(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());

    private readonly EnrichmentService _service = EnrichmentTestHelper.CreateService(_videoParser);

    [Fact]
    public void Merge_ShouldPreferTheHigherSource_AndKeepWhatTheOthersSaid()
    {
        // Arrange
        var title = new Fact<int?>(1, FactSource.Title);
        var url = new Fact<int?>(2, FactSource.Url);
        var api = new Fact<int?>(2, FactSource.ExternalApi);

        // Act
        var merged = new[] { title, api, url, title }.Aggregate((Fact<int?>?)null, FactMerger.Merge);

        // Assert: the address agrees, so only the title deviates
        Assert.NotNull(merged);
        Assert.Equal((2, FactSource.ExternalApi), (merged.Value, merged.Source));
        var deviation = Assert.Single(merged.Deviations);
        Assert.Equal((1, FactSource.Title), (deviation.Value, deviation.Source));
    }

    [Fact]
    public void Merge_ShouldKeepTheFirstFact_WhenTheSourcesAreEqual()
    {
        // Arrange
        var first = new Fact<string>("Zerrissen", FactSource.Title);
        var second = new Fact<string>("Zerrissen!", FactSource.Title);

        // Act
        var merged = FactMerger.Merge(first, second);

        // Assert
        Assert.Equal("Zerrissen", merged?.Value);
        Assert.Equal("Zerrissen!", Assert.Single(merged!.Deviations).Value);
    }

    [Fact]
    public async Task EnrichAsync_ShouldReadTitleAndTopic_AndStateOnlyWhatTheySay()
    {
        // Arrange
        var group = CreateGroup(CreateEntry("Folge 5: Zerrissen (S02/E05) (Audiodeskription)"));

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal("Tatort", result.Episode.SeriesName?.Value);
        Assert.Equal("Zerrissen", result.Episode.Title?.Value);
        Assert.Equal((2, FactSource.Title), (result.Episode.SeasonNumber?.Value, result.Episode.SeasonNumber?.Source));
        Assert.Equal(5, result.Episode.EpisodeNumber?.Value);
        Assert.True(result.Episode.IsEpisode?.Value);
        Assert.Null(result.Episode.IsTrailer);
        Assert.Null(result.Episode.IsInterview);
        var version = Assert.Single(result.Versions).Facts;
        Assert.True(version.HasAudiodescription?.Value);
        Assert.Null(version.HasSignLanguage);
        Assert.Null(version.HasClearLanguage);
        Assert.Null(version.Language);
    }

    [Fact]
    public async Task EnrichAsync_ShouldTakeTheSeasonFromTheAddress_AndKeepTheTitleForDiagnosis()
    {
        // Arrange
        var group = CreateGroup(CreateEntry("Hungry - Staffel 4 (3/6)", "Fernsehfilme und Serien - Serien", ArteUrl));

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal("Hungry", result.Episode.SeriesName?.Value);
        Assert.Equal("Hungry", result.Episode.Title?.Value);
        Assert.Equal((2, FactSource.Url), (result.Episode.SeasonNumber?.Value, result.Episode.SeasonNumber?.Source));
        Assert.Equal(3, result.Episode.EpisodeNumber?.Value);
        Assert.Equal(4, Assert.Single(result.Episode.SeasonNumber!.Deviations).Value);
    }

    [Fact]
    public async Task EnrichAsync_ShouldIgnoreTheAddress_WhenTheTitleNamesSeasonAndEpisode()
    {
        // Arrange
        var group = CreateGroup(CreateEntry("Crush (S04/E05)", "Hungry", ArteUrl));

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal((4, FactSource.Title), (result.Episode.SeasonNumber?.Value, result.Episode.SeasonNumber?.Source));
        Assert.Equal((5, FactSource.Title), (result.Episode.EpisodeNumber?.Value, result.Episode.EpisodeNumber?.Source));
    }

    [Theory]
    [InlineData("Hungry - (3/6) - Crush", null, "Hungry - (3/6) - Crush", "Hungry", null)]
    [InlineData("Folge 3: Crush", null, "Crush", "Serien", 3)] // counts within the season, no absolute number
    [InlineData("(3/6)", "Mein Abo", "Mein Abo", "Serien", null)]
    [InlineData("(3/6)", null, "Serien", "Serien", null)]
    public async Task EnrichAsync_ShouldDescribeArteEpisodes(string title, string? seriesName, string expectedTitle, string expectedSeries, int? overruledAbsoluteNumber)
    {
        // Arrange
        var entry = CreateEntry(title, "Serien", ArteUrl);

        // Act
        var result = await EnrichAsync(CreateGroup(entry), seriesName, CancellationToken.None);

        // Assert
        var info = result.ToVideoInfo(entry);
        Assert.NotNull(info);
        Assert.Equal((expectedTitle, expectedSeries), (info.Title, info.Topic));
        Assert.Equal((2, 3, (int?)null, true), (info.SeasonNumber, info.EpisodeNumber, info.AbsoluteEpisodeNumber, info.IsShow));
        Assert.Equal(overruledAbsoluteNumber, result.Episode.AbsoluteEpisodeNumber!.Deviations.SingleOrDefault()?.Value);
    }

    [Fact]
    public async Task EnrichAsync_ShouldPreferWhatMediathekViewProvides()
    {
        // Arrange: MediathekView does not fill these fields yet
        var entry = CreateEntry("Zerrissen (S01/E01) (Audiodeskription)") with { Language = "eng", HasAudiodescription = false, HasSignLanguage = true, HasClearLanguage = true };
        var group = CreateGroup(entry) with { GroupId = "group", SeasonNumber = 2, EpisodeNumber = 5, Type = ResultGroupType.Interview };

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal("group", result.GroupId);
        Assert.Equal((2, FactSource.MediathekView), (result.Episode.SeasonNumber?.Value, result.Episode.SeasonNumber?.Source));
        var info = result.ToVideoInfo(entry);
        Assert.Equal(
            new VideoInfo { Topic = "Tatort", Title = "Zerrissen", SeasonNumber = 2, EpisodeNumber = 5, IsShow = true, IsInterview = true, Language = "eng", HasSignLanguage = true, HasClearLanguage = true },
            info);
    }

    [Theory]
    [InlineData(ResultGroupType.Episode, true, false, false, 5)]
    [InlineData(ResultGroupType.Movie, false, false, false, 5)]
    [InlineData(ResultGroupType.Extra, false, false, false, 5)]
    [InlineData(ResultGroupType.Interview, false, false, true, 5)]
    [InlineData(ResultGroupType.Trailer, false, true, false, null)] // it must not take the place of the episode
    public async Task EnrichAsync_ShouldTakeOverTheTypeFromMediathekView(ResultGroupType type, bool isShow, bool isTrailer, bool isInterview, int? episodeNumber)
    {
        // Arrange
        var entry = CreateEntry("Zerrissen");
        var group = CreateGroup(entry) with { EpisodeNumber = 5, Type = type };

        // Act
        var info = (await EnrichAsync(group, null, CancellationToken.None)).ToVideoInfo(entry);

        // Assert
        Assert.NotNull(info);
        Assert.Equal((isShow, isTrailer, isInterview, episodeNumber), (info.IsShow, info.IsTrailer, info.IsInterview, info.EpisodeNumber));
    }

    [Fact]
    public async Task EnrichAsync_ShouldKeepTheVersionsApart_ButDescribeTheEpisodeOnce()
    {
        // Arrange: only the second version names the season
        var german = CreateEntry("Zerrissen");
        var english = CreateEntry("Zerrissen (S02/E05) (Englisch)");

        // Act
        var result = await EnrichAsync(CreateGroup(german, english), null, CancellationToken.None);

        // Assert
        Assert.Equal([german, english], result.Versions.Select(v => v.Entry));
        var germanInfo = result.ToVideoInfo(german);
        var englishInfo = result.ToVideoInfo(english);
        Assert.Equal((2, 5, "deu"), (germanInfo?.SeasonNumber, germanInfo?.EpisodeNumber, germanInfo?.Language));
        Assert.Equal(germanInfo! with { Language = "eng" }, englishInfo);
    }

    [Theory]
    [InlineData("Trailer: Zerrissen (S02/E05)", VideoKind.Trailer, null)]
    [InlineData("Interview zu Zerrissen", VideoKind.Interview, null)]
    [InlineData("Zerrissen (2) (S02/E05)", VideoKind.Programme, 2)]
    public async Task EnrichAsync_ShouldKeepOtherVideosApart_WhenMediathekViewGroupedThem(string otherTitle, VideoKind kind, int? part)
    {
        // Arrange: the other video between two versions of the episode
        var german = CreateEntry("Zerrissen (S02/E05)");
        var other = CreateEntry(otherTitle);
        var english = CreateEntry("Zerrissen (S02/E05) (Englisch)");

        // Act
        var groups = await _service.EnrichAsync(CreateGroup(german, other, english) with { GroupId = "group" }, null, CancellationToken.None);

        // Assert
        Assert.Equal([[german, english], [other]], groups.Select(group => group.Versions.Select(version => version.Entry).ToArray()));
        Assert.Equal([new VideoRole(VideoKind.Programme, null), new VideoRole(kind, part)], groups.Select(group => group.Episode.Role));
        Assert.Equal(2, groups.Select(group => group.Key).Distinct().Count());
    }

    [Fact]
    public async Task EnrichAsync_ShouldBelieveMediathekView_WhenTheTitleSoundsLikeATrailer()
    {
        // Arrange
        var group = CreateGroup(CreateEntry("Trailer Park"), CreateEntry("Hinter den Kulissen")) with { Type = ResultGroupType.Episode };

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal(2, result.Versions.Count);
        Assert.Equal(VideoKind.Programme, result.Episode.Role.Kind);
    }

    [Theory]
    [InlineData("Zerrissen - Staffel 3", "Zerrissen (S02/E05)", 2, 5)]
    [InlineData("Zerrissen (S02/E05)", "Zerrissen - Staffel 3", 2, 5)]
    [InlineData("Zerrissen (S02/E05)", "Zerrissen (S03/E06)", 2, 5)] // both complete: the first one
    [InlineData("Zerrissen - Staffel 3", "Zerrissen - Staffel 2", 3, null)]
    [InlineData("Zerrissen", "Zerrissen - Staffel 3", 3, null)]
    public async Task EnrichAsync_ShouldTakeSeasonAndEpisodeFromTheSameTitle(string first, string second, int expectedSeason, int? expectedEpisode)
    {
        // Arrange
        var group = CreateGroup(CreateEntry(first), CreateEntry(second));

        // Act
        var result = await EnrichAsync(group, null, CancellationToken.None);

        // Assert
        Assert.Equal((expectedSeason, expectedEpisode), (result.Episode.SeasonNumber?.Value, result.Episode.EpisodeNumber?.Value));
    }

    [Fact]
    public async Task EnrichAsync_ShouldAskFromTheLowestSourceToTheHighest_WhateverTheOrderOfRegistration()
    {
        // Arrange
        EntryFacts? known = null;
        var api = new Mock<IEnricher>();
        api.Setup(x => x.Source).Returns(FactSource.ExternalApi);
        api
            .Setup(x => x.EnrichAsync(It.IsAny<EnrichmentContext>(), It.IsAny<CancellationToken>()))
            .Callback((EnrichmentContext context, CancellationToken _) => known = context.Known)
            .ReturnsAsync((EntryFacts?)null);
        var service = new EnrichmentService([api.Object, new ArteUrlEnricher(), new TitleEnricher(_videoParser)], Mock.Of<ILogger<EnrichmentService>>());

        // Act
        await service.EnrichAsync(CreateGroup(CreateEntry("Hungry - (3/6)", websiteUrl: ArteUrl)), null, CancellationToken.None);

        // Assert
        Assert.Equal("Hungry", known?.Episode.Title?.Value);
        Assert.Equal(2, known?.Episode.SeasonNumber?.Value);
    }

    [Fact]
    public async Task EnrichAsync_ShouldGoOnWithoutASource_WhenItFails()
    {
        // Arrange
        var api = new Mock<IEnricher>();
        api.Setup(x => x.Source).Returns(FactSource.ExternalApi);
        api.Setup(x => x.EnrichAsync(It.IsAny<EnrichmentContext>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("offline"));
        var service = new EnrichmentService([new TitleEnricher(_videoParser), api.Object], Mock.Of<ILogger<EnrichmentService>>());

        // Act
        var result = Assert.Single(await service.EnrichAsync(CreateGroup(CreateEntry("Zerrissen (S02/E05)")), null, CancellationToken.None));

        // Assert
        Assert.Equal("Zerrissen", result.Episode.Title?.Value);
    }

    [Fact]
    public async Task EnrichAsync_ShouldStop_WhenItIsCancelled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var api = new Mock<IEnricher>();
        api
            .Setup(x => x.EnrichAsync(It.IsAny<EnrichmentContext>(), It.IsAny<CancellationToken>()))
            .Returns(async (EnrichmentContext _, CancellationToken token) =>
            {
                await cancellation.CancelAsync();
                token.ThrowIfCancellationRequested();
                return null;
            });
        var service = new EnrichmentService([api.Object], Mock.Of<ILogger<EnrichmentService>>());

        // Act
        var act = () => service.EnrichAsync(CreateGroup(CreateEntry("Zerrissen")), null, cancellation.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }

    [Fact]
    public async Task DescribeSingleItemAsync_ShouldNameTheFormatOfTheSubtitleThatIsDownloaded()
    {
        // Arrange
        var entry = CreateEntry("Zerrissen") with
        {
            SubtitleUrls = [new SubtitleUrlDto { Url = "https://example.org/sub.xml", Type = SubtitleType.TTML }, new SubtitleUrlDto { Url = "https://example.org/sub.vtt", Type = SubtitleType.WEBVTT }],
        };

        // Act
        var info = await _service.DescribeSingleItemAsync(entry, CancellationToken.None);

        // Assert
        Assert.Equal(("Tatort", SubtitleType.WEBVTT), (info?.Topic, info?.SubtitleType));
    }

    [Fact]
    public void RegisterServices_ShouldRegisterEverySource()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache(); // Jellyfin's own
        var sources = typeof(IEnricher).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IEnricher)));

        // Act
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Assert
        using var provider = services.BuildServiceProvider();
        Assert.Equal(sources.OrderBy(type => type.Name), provider.GetServices<IEnricher>().Select(source => source.GetType()).OrderBy(type => type.Name));
        Assert.IsType<EnrichmentService>(provider.GetRequiredService<IEnrichmentService>());
    }

    private async Task<EnrichedGroup> EnrichAsync(ResultGroupDto group, string? seriesName, CancellationToken cancellationToken) =>
        Assert.Single(await _service.EnrichAsync(group, seriesName, cancellationToken));

    private static ResultGroupDto CreateGroup(params ResultItemDto[] versions) => new() { Versions = versions };

    private static ResultItemDto CreateEntry(string title, string topic = "Tatort", string? websiteUrl = null) => new()
    {
        Id = title,
        Channel = "ARD",
        Topic = topic,
        Title = title,
        Description = string.Empty,
        WebsiteUrl = websiteUrl,
        VideoUrls = [],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
