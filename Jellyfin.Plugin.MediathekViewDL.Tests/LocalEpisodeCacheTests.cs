using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class LocalEpisodeCacheTests
{
    [Fact]
    public void Contains_SeasonAndEpisode_ReturnsTrue()
    {
        var cache = new LocalEpisodeCache();
        cache.Add(1, 1, null, "path/to/file.mp4", "deu");

        Assert.True(cache.Contains(1, 1, null, "deu"));
        Assert.True(cache.Contains(1, 1, 999, "deu")); // Should match on S/E regardless of abs
        Assert.False(cache.Contains(1, 1, null, "eng")); // Different language
    }

    [Fact]
    public void Contains_AbsoluteEpisode_ReturnsTrue()
    {
        var cache = new LocalEpisodeCache();
        cache.Add(null, null, 10, "path/to/file.mp4", "deu");

        Assert.True(cache.Contains(null, null, 10, "deu"));
        Assert.True(cache.Contains(99, 99, 10, "deu"));
        Assert.False(cache.Contains(null, null, 10, "eng")); // Different language
    }

    [Fact]
    public void Contains_MixedData_ReturnsCorrectly()
    {
        var cache = new LocalEpisodeCache();
        // Add S1E1
        cache.Add(1, 1, null, "path/to/file.mp4", "deu");
        // Add Abs 5
        cache.Add(null, null, 5, "path/to/file.mp4", "eng");

        // Match S1E1
        Assert.True(cache.Contains(1, 1, null, "deu"));
        
        // Match Abs 5
        Assert.True(cache.Contains(null, null, 5, "eng"));
        
        // Mixed language checks
        Assert.False(cache.Contains(1, 1, null, "eng"));
        Assert.False(cache.Contains(null, null, 5, "deu"));

        // Match S1E1 with wrong Abs (should match because S/E matches)
        Assert.True(cache.Contains(1, 1, 999, "deu"));

        // Match Abs 5 with wrong S/E (should match because Abs matches)
        Assert.True(cache.Contains(99, 99, 5, "eng"));

        // No match
        Assert.False(cache.Contains(1, 2, null, "deu"));
        Assert.False(cache.Contains(null, null, 6, "eng"));
    }

    [Fact]
    public void Contains_ShouldTellThePartsOfAnEpisodeApart()
    {
        // Arrange
        var cache = new LocalEpisodeCache();
        cache.Add(16, 8, null, "part1.mkv", part: 1);

        // Act & Assert
        Assert.True(cache.Contains(16, 8, null, part: 1));
        Assert.False(cache.Contains(16, 8, null, part: 2));
        Assert.True(cache.Contains(16, 8, null)); // the whole episode in one video
    }

    [Fact]
    public void Contains_ShouldCountAFileWithoutPart_ForEveryPart()
    {
        // Arrange: a complete recording, or a file from before the part was in the name
        var cache = new LocalEpisodeCache();
        cache.Add(16, 8, null, "whole.mkv");

        // Act & Assert
        Assert.True(cache.Contains(16, 8, null, part: 1));
        Assert.True(cache.Contains(16, 8, null, part: 2));
    }

    [Fact]
    public void GetExistingFilePath_ShouldReturnTheWantedPart()
    {
        // Arrange
        var cache = new LocalEpisodeCache();
        cache.Add(16, 8, null, "part1.mkv", part: 1);
        cache.Add(16, 8, null, "part2.mkv", part: 2);

        // Act
        var path = cache.GetExistingFilePath(new VideoInfo { SeasonNumber = 16, EpisodeNumber = 8, PartNumber = 1 });

        // Assert
        Assert.Equal("part1.mkv", path);
    }

    [Theory]
    [InlineData(1, 1, null)]
    [InlineData(null, null, 10)]
    public void Contains_ShouldTellTheVersionsOfAnEpisodeApart(int? season, int? episode, int? absolute)
    {
        // Arrange
        var regular = new VideoInfo { SeasonNumber = season, EpisodeNumber = episode, AbsoluteEpisodeNumber = absolute };
        VideoInfo[] versions =
        [
            regular,
            regular with { Language = "eng" },
            regular with { HasAudiodescription = true },
            regular with { HasSignLanguage = true },
            regular with { HasClearLanguage = true },
        ];

        foreach (var existing in versions)
        {
            var cache = new LocalEpisodeCache();
            cache.Add(existing, "existing.mkv");

            // Act
            var found = versions.Where(cache.Contains);

            // Assert
            Assert.Equal([existing], found);
            Assert.Equal("existing.mkv", cache.GetExistingFilePath(existing));
        }
    }

    [Fact]
    public void Counts_ShouldCountAnEpisodeOnce_WhenSeveralVersionsExist()
    {
        // Arrange
        var cache = new LocalEpisodeCache();
        var episode = new VideoInfo { SeasonNumber = 1, EpisodeNumber = 1, AbsoluteEpisodeNumber = 1 };

        // Act
        cache.Add(episode, "a.mkv");
        cache.Add(episode with { HasAudiodescription = true }, "a [AD].deu.mka");

        // Assert
        Assert.Equal(1, cache.SeasonEpisodeCount);
        Assert.Equal(1, cache.AbsoluteEpisodeCount);
    }

    [Theory]
    [InlineData("Dezember: Lola geht Eislaufen", true)]
    [InlineData("Dezember: Wer malt den schönsten Tannenbaum?", false)]
    [InlineData("?!", false)]
    public void Contains_ShouldCompareTheTitle_WhenTheAbsoluteNumberIsNotEnough(string title, bool expected)
    {
        // Arrange
        var cache = new LocalEpisodeCache();
        var episode = new VideoInfo { AbsoluteEpisodeNumber = 13 };
        cache.Add(episode, "013 - Dezember_ Lola geht Eislaufen - KiKA.mkv", "Dezember_ Lola geht Eislaufen - KiKA");

        // Act
        var found = cache.Contains(episode with { Title = title });

        // Assert
        Assert.Equal(expected, found);
    }
}
