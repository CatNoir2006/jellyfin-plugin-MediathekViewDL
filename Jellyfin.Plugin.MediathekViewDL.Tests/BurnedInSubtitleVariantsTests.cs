using System;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class BurnedInSubtitleVariantsTests
{
    private const string Episode = "Life on Mars: Gefangen in den 70ern - Staffel 1 (1/8)";

    private static ResultItemDto Result(string title, string channel = "ARTE.DE") => new()
    {
        Id = title,
        Title = title,
        Topic = "Life on Mars",
        Channel = channel,
        Description = string.Empty,
        VideoUrls = Array.Empty<VideoUrlDto>(),
        SubtitleUrls = Array.Empty<SubtitleUrlDto>(),
        ExternalIds = Array.Empty<ExternalId>()
    };

    [Fact]
    public void FindDuplicates_ShouldFlagBurnedInVariants_WhenTheirCounterpartsAreListed()
    {
        // Arrange: what MediathekView makes of one arte episode.
        var plain = Result(Episode);
        var withSubs = Result(Episode + " (mit Untertitel)");
        var ov = Result(Episode + " (Originalversion)");
        var ovWithSubs = Result(Episode + " (Originalversion mit Untertitel)");

        // Act
        var duplicates = BurnedInSubtitleVariants.FindDuplicates(new[] { plain, withSubs, ov, ovWithSubs });

        // Assert
        Assert.Equal(new[] { withSubs, ovWithSubs }, duplicates.OrderBy(d => d.Title.Length));
    }

    [Fact]
    public void FindDuplicates_ShouldKeepTheOnlyOriginalVersion_EvenWithBurnedInSubtitles()
    {
        // Arrange: sometimes arte offers the original version only with subtitles.
        var plain = Result(Episode);
        var ovWithSubs = Result(Episode + " (Originalversion mit Untertitel)");

        // Act
        var duplicates = BurnedInSubtitleVariants.FindDuplicates(new[] { plain, ovWithSubs });

        // Assert
        Assert.Empty(duplicates);
    }

    [Fact]
    public void FindDuplicates_ShouldNotMatchAcrossChannels()
    {
        // Arrange
        var plain = Result(Episode, "ARTE.FR");
        var withSubs = Result(Episode + " (mit Untertitel)");

        // Act
        var duplicates = BurnedInSubtitleVariants.FindDuplicates(new[] { plain, withSubs });

        // Assert
        Assert.Empty(duplicates);
    }
}
