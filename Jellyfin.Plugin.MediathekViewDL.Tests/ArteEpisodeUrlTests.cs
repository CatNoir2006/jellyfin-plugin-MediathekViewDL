using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArteEpisodeUrlTests
{
    [Theory]
    [InlineData("https://www.arte.tv/de/videos/123331-017-A/ashes-to-ashes-zurueck-in-die-80er-staffel-3-1-8/", 3, 1)]
    [InlineData("https://www.arte.tv/de/videos/123331-008-A/ashes-to-ashes-zurueck-in-die-80er-staffel-1-8-8/", 1, 8)]
    [InlineData("https://www.arte.tv/de/videos/112349-001-A/life-on-mars-gefangen-in-den-70ern-staffel-1-1-8", 1, 1)]
    [InlineData("https://www.arte.tv/fr/videos/129848-012-A/beforeigners-saison-2-6-6/", 2, 6)]
    [InlineData("https://www.arte.tv/it/videos/129848-012-A/beforeigners-stagione-2-6-6/", 2, 6)]
    [InlineData("https://www.arte.tv/es/videos/129848-012-A/beforeigners-temporada-2-6-6/", 2, 6)]
    [InlineData("https://www.arte.tv/en/videos/127262-011-A/hungry-season-2-5-6/", 2, 5)]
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

    [Theory]
    [InlineData("Hungry (5/6) - Temporada 2", 2, 5)]
    [InlineData("Przybysze (6/6) - Sezon 2", 2, 6)]
    [InlineData("Happiness (9/9) Sezon 2 - Bezsenna noc", 2, 9)]
    [InlineData("Una ópera en guerra (1/4) - Una temporada en la Ópera Nacional de Kiev", 0, 0)]
    [InlineData("Hungry (7/6) - Temporada 2", 2, 7)]
    [InlineData("Happy Valley - Temporada 2 (3/6)", 2, 3)]
    [InlineData("La vida en juego (6/8) - Enero - Temporada 2", 2, 6)]
    [InlineData("Temporada 2 (1/4) - Temporada 3", 2, 1)]
    public void TryParseTitle_ShouldReadASeasonAfterTheCounter(string title, int season, int episode)
    {
        // Arrange (the title is the input)

        // Act
        var found = ArteEpisodeUrl.TryParseTitle(title, out var actualSeason, out var actualEpisode);

        // Assert: there is no seventh episode of six
        Assert.Equal((season, episode), (actualSeason, actualEpisode));
        Assert.Equal(episode is > 0 and not 7, found);
    }

    [Theory]
    [InlineData("Beforeigners - Saison 2 (6/6)", "Beforeigners (6/6)")]
    [InlineData("Przybysze (6/6) - Sezon 2", "Przybysze (6/6)")]
    [InlineData("Masters of Sex - Saison 4 (10/10) - Mariage", "Masters of Sex (10/10) - Mariage")]
    [InlineData("Milan - La saison des amours (3/5)", "Milan - La saison des amours (3/5)")]
    public void RemoveSeason_ShouldOnlyRemoveASeasonWithANumber(string title, string expected)
    {
        // Arrange (the title is the input)

        // Act
        var cleaned = ArteEpisodeUrl.RemoveSeason(title);

        // Assert
        Assert.Equal(expected, cleaned);
    }

    [Theory]
    [InlineData("https://www.arte.tv/de/videos/129848-012-A/beforeigners-moerderische-zeiten-staffel-2-6-6/", "129848-012-A")]
    [InlineData("https://www.arte.tv/pl/videos/129848-012-A/przybysze-6-6/", "129848-012-A")]
    [InlineData("https://www.arte.tv/ro/videos/129848-012-a", "129848-012-A")]
    [InlineData("https://www.arte.tv/de/videos/RC-022710/karambolage/", null)]
    [InlineData("https://www.ardmediathek.de/fr/videos/129848-012-A/", null)]
    [InlineData(null, null)]
    public void GetProgramme_ShouldBeTheSameOnThePagesOfAllLanguages(string? url, string? expected)
    {
        // Arrange (the URL is the input)

        // Act
        var programme = ArteEpisodeUrl.GetProgramme(url);

        // Assert
        Assert.Equal(expected, programme);
    }

    [Fact]
    public void GetPageRank_ShouldPutTheGermanPageFirst()
    {
        // Arrange
        var pages = new[] { "it", "FR", "es", "DE", "en" };

        // Act
        var ordered = pages.OrderBy(page => ArteEpisodeUrl.GetPageRank($"https://www.arte.tv/{page}/videos/129848-012-A/"), StringComparer.Ordinal);

        // Assert
        Assert.Equal(["DE", "FR", "en", "es", "it"], ordered);
        Assert.Equal(ArteEpisodeUrl.GetPageRank("https://www.zdf.de/fr/videos/129848-012-A/"), ArteEpisodeUrl.GetPageRank(null));
    }
}
