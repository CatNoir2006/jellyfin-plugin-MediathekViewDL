using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class EpisodeLabelTests
{
    [Theory]
    [InlineData(1, 2, null, null, "Beforeigners", "Beforeigners - S01E02 - Mörderische Zeiten")]
    [InlineData(1, 2, null, null, null, "S01E02 - Mörderische Zeiten")]
    [InlineData(1, 2, null, 2, null, "S01E02 Teil 2 - Mörderische Zeiten")]
    [InlineData(2026, 112, null, null, "", "S2026E112 - Mörderische Zeiten")]
    [InlineData(null, null, 1534, null, "Beforeigners", "Beforeigners - Folge 1534 - Mörderische Zeiten")]
    [InlineData(1, null, null, null, "Beforeigners", "Mörderische Zeiten")]
    [InlineData(null, null, null, null, "Beforeigners", "Mörderische Zeiten")] // a film
    public void AddTo_ShouldTellEpisodesApart(int? season, int? episode, int? absolute, int? part, string? series, string expected)
    {
        Assert.Equal(expected, EpisodeLabel.AddTo("Mörderische Zeiten", season, episode, absolute, part, series));
    }

    [Fact]
    public void AddTo_ShouldNotRepeatTheNumber()
    {
        Assert.Equal("Das Brot (S01/E02)", EpisodeLabel.AddTo("Das Brot (S01/E02)", 1, 2, null, null, "Karambolage"));
    }
}
