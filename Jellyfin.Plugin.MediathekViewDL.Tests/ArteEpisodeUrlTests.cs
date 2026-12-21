using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArteEpisodeUrlTests
{
    [Theory]
    [InlineData("https://www.arte.tv/de/videos/123331-017-A/ashes-to-ashes-zurueck-in-die-80er-staffel-3-1-8/", 3, 1)]
    [InlineData("https://www.arte.tv/de/videos/123331-008-A/ashes-to-ashes-zurueck-in-die-80er-staffel-1-8-8/", 1, 8)]
    [InlineData("https://www.arte.tv/de/videos/112349-001-A/life-on-mars-gefangen-in-den-70ern-staffel-1-1-8", 1, 1)]
    public void TryParse_ShouldReadSeasonAndEpisode_FromArtesPageName(string url, int season, int episode)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ArteEpisodeUrl.TryParse(url, out var actualSeason, out var actualEpisode);

        // Assert
        Assert.True(found);
        Assert.Equal(season, actualSeason);
        Assert.Equal(episode, actualEpisode);
    }

    [Theory]
    [InlineData("https://www.arte.tv/de/videos/127960-000-A/flow/")]
    [InlineData("https://www.ardmediathek.de/video/serie-staffel-3-1-8/Y3JpZDovL2FyZC5kZQ")]
    [InlineData("https://www.arte.tv/de/videos/1-A/serie-staffel-1-9-8/")]
    [InlineData(null)]
    public void TryParse_ShouldReturnFalse_WithoutASeasonInAnArtePageName(string? url)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ArteEpisodeUrl.TryParse(url, out _, out _);

        // Assert
        Assert.False(found);
    }

    [Fact]
    public void TryApply_ShouldFillInSeasonAndEpisode()
    {
        // Arrange
        var videoInfo = new VideoInfo { Title = "Hungry - (3/6) - Crush", SeasonNumber = 2, AbsoluteEpisodeNumber = 3 };

        // Act
        var applied = ArteEpisodeUrl.TryApply(videoInfo, "https://www.arte.tv/de/videos/123-003-A/hungry-staffel-2-3-6/");

        // Assert
        Assert.True(applied);
        Assert.Equal(2, videoInfo.SeasonNumber);
        Assert.Equal(3, videoInfo.EpisodeNumber);
        Assert.Null(videoInfo.AbsoluteEpisodeNumber);
        Assert.True(videoInfo.IsShow);
    }

    [Fact]
    public void TryApply_ShouldKeepTheNumbering_WhenTheTitleNamedIt()
    {
        // Arrange
        var videoInfo = new VideoInfo { Title = "Crush", SeasonNumber = 4, EpisodeNumber = 5, IsShow = true };

        // Act
        var applied = ArteEpisodeUrl.TryApply(videoInfo, "https://www.arte.tv/de/videos/123-003-A/hungry-staffel-2-3-6/");

        // Assert
        Assert.False(applied);
        Assert.Equal(4, videoInfo.SeasonNumber);
        Assert.Equal(5, videoInfo.EpisodeNumber);
    }

    [Theory]
    [InlineData("Beforeigners - Mörderische Zeiten - (1/6)", "Beforeigners - Mörderische Zeiten")]
    [InlineData("Ashes to Ashes – Zurück in die 80er (1/8)", "Ashes to Ashes – Zurück in die 80er")]
    [InlineData("Mord im Mittsommer - (3/3) - Fall 25: Amanda", "Mord im Mittsommer")]
    [InlineData("(3/6) - Crush", null)]
    [InlineData("Film (2009)", null)]
    public void GetSeriesName_ShouldReturnThePartBeforeTheCounter(string title, string? expected)
    {
        // Arrange (the title is the input)

        // Act
        var name = ArteEpisodeUrl.GetSeriesName(title);

        // Assert
        Assert.Equal(expected, name);
    }

    [Theory]
    [InlineData("Ashes to Ashes – Zurück in die 80er - (1/8)", "Ashes to Ashes – Zurück in die 80er")]
    [InlineData("Gefangen in den 70ern (8/8)", "Gefangen in den 70ern")]
    [InlineData("Film (2009)", "Film (2009)")]
    public void RemoveEpisodeCounter_ShouldDropOnlyATrailingCounter(string title, string expected)
    {
        // Arrange (the title is the input)

        // Act
        var cleaned = ArteEpisodeUrl.RemoveEpisodeCounter(title);

        // Assert
        Assert.Equal(expected, cleaned);
    }
}
