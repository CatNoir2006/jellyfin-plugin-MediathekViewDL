using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using MediaBrowser.Controller;
using MediathekView.Api.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class GroupMergerTests
{
    private static readonly VideoRole _programme = new(VideoKind.Programme, null);

    [Fact]
    public void Merge_ShouldLeaveGroupsAlone_WhenMediathekViewDidNotGroupThem()
    {
        // Arrange: same title and same number, but the plugin does not recognize episodes itself yet
        var groups = new[] { CreateGroup("1", season: 2), CreateGroup("2", season: 2) };

        // Act
        var merged = EnrichmentTestHelper.CreateMerger().Merge(groups);

        // Assert
        Assert.Equal(groups, merged);
    }

    [Fact]
    public void Merge_ShouldMergeWhatMediathekViewGrouped_InThePlaceOfTheFirstPart()
    {
        // Arrange
        var groups = new[] { CreateGroup("1", "a", season: 2), CreateGroup("2"), CreateGroup("3", "b"), CreateGroup("4", "a", season: 3, episode: 5) };

        // Act
        var merged = EnrichmentTestHelper.CreateMerger().Merge(groups);

        // Assert
        Assert.Equal(["1,4", "2", "3"], merged.Select(GetIds));
        Assert.Equal(new GroupKey("a", GroupKeyOrigin.MediathekView, _programme), merged[0].Key);
        Assert.Equal(new GroupKey("2", GroupKeyOrigin.Derived, _programme), merged[1].Key);

        // S03E05 beats the mere season 2, which is kept for the diagnosis. S02E05 is what nobody said.
        var episode = merged[0].Episode;
        Assert.Equal((3, 5), (episode.SeasonNumber?.Value, episode.EpisodeNumber?.Value));
        Assert.Equal(2, Assert.Single(episode.SeasonNumber!.Deviations).Value);
    }

    [Fact]
    public void Merge_ShouldOnlyMergeVersionsOfTheSameVideo()
    {
        // Arrange: an episode, its trailer, an interview and the second half, two entries each
        var yes = new Fact<bool>(true, FactSource.Title);
        var facts = new[]
        {
            new EpisodeFacts(),
            new EpisodeFacts { IsTrailer = yes },
            new EpisodeFacts { IsInterview = yes },
            new EpisodeFacts { PartNumber = new Fact<int?>(2, FactSource.Title) },
        };
        var groups = Enumerable.Range(0, 8).Select(i => CreateGroup($"{i}", "a") with { Episode = facts[i % 4] });

        // Act
        var merged = EnrichmentTestHelper.CreateMerger().Merge(groups.ToList());

        // Assert
        Assert.Equal(["0,4", "1,5", "2,6", "3,7"], merged.Select(GetIds));
        Assert.Equal(4, merged.Select(group => group.Key).Distinct().Count());
    }

    [Fact]
    public void Merge_ShouldNotMergeATrailerOfArte_WithItsEpisode()
    {
        // Arrange: MediathekView may put them in one group, but each has a number of its own
        var trailer = new EpisodeFacts { IsTrailer = new Fact<bool>(true, FactSource.Title) };
        var groups = new[]
        {
            AtArte(CreateGroup("1", "a"), "129848-012-A"),
            AtArte(CreateGroup("2", "a") with { Episode = trailer }, "129848-912-A"),
            AtArte(CreateGroup("3", "a") with { Episode = trailer }, "129848-012-A"), // same number, only the title differs
        };

        // Act
        var merged = EnrichmentTestHelper.CreateMerger().Merge(groups[..2]);
        var sameNumber = EnrichmentTestHelper.CreateMerger().Merge([groups[0], groups[2]]);

        // Assert
        Assert.Equal(["1", "2"], merged.Select(GetIds));
        Assert.Equal(["1,3"], sameNumber.Select(GetIds));
    }

    [Fact]
    public void Merge_ShouldChainTheRules()
    {
        // Arrange: 1 and 4 have nothing in common, but both belong to 3
        var firstRule = CreateRule(("1", "x"), ("3", "x"));
        var secondRule = CreateRule(("3", "y"), ("4", "y"), ("2", "z"));
        var merger = new GroupMerger([firstRule, secondRule], Mock.Of<ILogger<GroupMerger>>());

        // Act
        var merged = merger.Merge([CreateGroup("1"), CreateGroup("2"), CreateGroup("3"), CreateGroup("4")]);

        // Assert
        Assert.Equal(["1,3,4", "2"], merged.Select(GetIds));
    }

    [Fact]
    public void Merge_ShouldConnectGroupsThatWereAlreadyMergedWithOthers()
    {
        // Arrange: the second rule connects the pairs 1+3 and 2+4 by their last parts
        var firstRule = CreateRule(("1", "x"), ("3", "x"), ("2", "y"), ("4", "y"));
        var secondRule = CreateRule(("3", "z"), ("4", "z"));
        var merger = new GroupMerger([firstRule, secondRule], Mock.Of<ILogger<GroupMerger>>());

        // Act
        var merged = merger.Merge([CreateGroup("1"), CreateGroup("2"), CreateGroup("3"), CreateGroup("4")]);

        // Assert
        Assert.Equal(["1,2,3,4"], merged.Select(GetIds));
    }

    [Fact]
    public void Merge_ShouldKeepTheIdOfMediathekView_WhenOnlyALaterPartHasOne()
    {
        // Arrange
        var merger = new GroupMerger([CreateRule(("1", "x"), ("2", "x"))], Mock.Of<ILogger<GroupMerger>>());

        // Act
        var merged = merger.Merge([CreateGroup("1"), CreateGroup("2", "a")]);

        // Assert
        Assert.Equal(new GroupKey("a", GroupKeyOrigin.MediathekView, _programme), Assert.Single(merged).Key);
    }

    [Fact]
    public void RegisterServices_ShouldRegisterEveryRule()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        var rules = typeof(IGroupingRule).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IGroupingRule)));

        // Act
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Assert
        using var provider = services.BuildServiceProvider();
        Assert.Equal(rules.OrderBy(type => type.Name), provider.GetServices<IGroupingRule>().Select(rule => rule.GetType()).OrderBy(type => type.Name));
        Assert.IsType<GroupMerger>(provider.GetRequiredService<IGroupMerger>());
    }

    private static EnrichedGroup AtArte(EnrichedGroup group, string programme) => group with
    {
        Versions = group.Versions.Select(version => version with { Entry = version.Entry with { WebsiteUrl = $"https://www.arte.tv/de/videos/{programme}/zerrissen/" } }).ToList(),
    };

    private static string GetIds(EnrichedGroup group) => string.Join(',', group.Versions.Select(version => version.Entry.Id));

    private static IGroupingRule CreateRule(params (string Id, string Key)[] keys)
    {
        var rule = new Mock<IGroupingRule>();
        rule
            .Setup(x => x.GetKey(It.IsAny<EnrichedGroup>()))
            .Returns((EnrichedGroup group) => keys.Where(k => k.Id == GetIds(group)).Select(k => k.Key).SingleOrDefault());
        return rule.Object;
    }

    private static EnrichedGroup CreateGroup(string id, string? groupId = null, int? season = null, int? episode = null) => new()
    {
        GroupId = groupId,
        Episode = new EpisodeFacts
        {
            Title = new Fact<string>("Zerrissen", FactSource.Title),
            SeasonNumber = season is null ? null : new Fact<int?>(season, FactSource.Title),
            EpisodeNumber = episode is null ? null : new Fact<int?>(episode, FactSource.Title),
        },
        Versions =
        [
            new EnrichedVersion(
                new ResultItemDto { Id = id, Channel = "ARD", Topic = "Tatort", Title = "Zerrissen", Description = string.Empty, VideoUrls = [], SubtitleUrls = [], ExternalIds = [] },
                VersionFacts.Empty),
        ],
    };
}
