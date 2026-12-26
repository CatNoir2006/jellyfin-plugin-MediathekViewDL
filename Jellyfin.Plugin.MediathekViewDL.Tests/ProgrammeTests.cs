using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Two programmes with the same title. All of these were listed like this.
/// </summary>
public class ProgrammeTests
{
    [Theory]
    [InlineData("084085-282-A", 130, "084085-283-A", 130, false, true)] // "Rendezvous Kultur", every episode is that long
    [InlineData("114674-002-A", 1361, "114674-003-A", 1603, false, true)] // "Kiew: Ein Opernhaus im Krieg"
    [InlineData("129948-000-A", 5429, "129956-000-A", 8953, false, true)] // "45. Weltfestival des Zirkus von Morgen"
    [InlineData("115078-222-A", 2753, "132109-001-A", 2753, false, true)] // "28 Minuten" of the next year
    [InlineData("129830-003-A", 1756, "129915-003-A", 1769, true, true)] // "Idealne życie": the Polish page does not name the season
    [InlineData("127443-010-A", 1501, "127443-030-A", 1500, true, true)] // "Please Like Me"
    [InlineData("134291-000-A", 157, "134320-000-A", 157, false, false)] // "Suède : nouveau durcissement ...", listed twice
    [InlineData("134291-000-A", 157, "134320-000-A", 158, false, false)] // rounded
    [InlineData("129915-003-A", 1769, "140001-003-A", 1769, true, false)] // an episode that is listed again with another number
    [InlineData("085373-003-A", 2598, "085373-003-F", 3135, false, true)] // a longer cut
    [InlineData("129417-003-A", 1809, "129417-003-F", 1809, false, false)] // the same one once more
    [InlineData("129417-003-A", 1809, "129417-003-A", 1700, false, false)]
    [InlineData("134291-000-A", 0, "134320-000-A", 157, false, true)] // better twice than not at all
    public void IsOther_ShouldTellProgrammesApart(string number, int seconds, string otherNumber, int otherSeconds, bool hasEpisodeNumber, bool expected)
    {
        // Arrange
        var programme = new Programme(number, TimeSpan.FromSeconds(seconds), hasEpisodeNumber);
        var other = new Programme(otherNumber, TimeSpan.FromSeconds(otherSeconds), false);

        // Act & Assert
        Assert.Equal(expected, programme.IsOther(other));
        Assert.Equal(expected, other.IsOther(programme));
    }

    [Theory]
    [InlineData("WDR", "a", 1721, "deu", "WDR", "b", 1715, "deu", true)] // "Westpol", every week
    [InlineData("ORF", "a", 1434, "deu", "ORF", "b", 1434, "deu", false)] // "Pippi Langstrumpf: Der versuchte Diebstahl", listed twice
    [InlineData("ORF", "a", 1434, "deu", "ORF", "a", 1450, "deu", false)] // the same page
    [InlineData("KiKA", "a", 5492, "deu", "ZDF-tivi", "b", 5492, "deu", false)] // "Michel in der Suppenschüssel"
    [InlineData("ORF", "a", 4925, "deu", "WDR", "b", 4821, "deu", false)] // "Drei Haselnüsse für Aschenbrödel", cut in another way
    [InlineData("WDR", "a", 1721, "deu", "WDR", "b", 1715, "eng", false)] // another version of the same programme
    [InlineData("WDR", "a", 0, "deu", "WDR", "b", 1715, "deu", false)] // nothing says that it is another one
    [InlineData("WDR", "a", 1721, null, "WDR", "b", 1715, "deu", true)] // saved before the plugin noted the language
    public void IsOther_ShouldLookAtTheLength_ForOtherBroadcasters(string channel, string page, int seconds, string? language, string otherChannel, string otherPage, int otherSeconds, string otherLanguage, bool expected)
    {
        // Arrange
        static Programme Create(string channel, string page, int seconds, string? language, bool isAudioDescription = false) =>
            Programme.Of(new MediaMetadata { Channel = channel, WebsiteUrl = $"https://example.org/{page}", DurationSeconds = seconds, Language = language, HasAudiodescription = isAudioDescription })!;
        var programme = Create(channel, page, seconds, language);
        var other = Create(otherChannel, otherPage, otherSeconds, otherLanguage);

        // Act & Assert: an audio description is never another programme
        Assert.Equal(expected, programme.IsOther(other));
        Assert.Equal(expected, other.IsOther(programme));
        Assert.False(programme.IsOther(Create(otherChannel, otherPage, otherSeconds, otherLanguage, isAudioDescription: true)));
    }

    [Theory]
    [InlineData("Silvia kocht", 26, "Silvia kocht", 30, true)] // always 24:30
    [InlineData("Silvia kocht", 26, "Silvia kocht", 26, false)] // listed twice
    [InlineData("Silvia kocht", 26, "Silvia kocht (Gebärdensprache)", 30, true)] // must not go next to the other episode
    [InlineData("Silvia kocht", 26, "Silvia kocht (Gebärdensprache)", 26, false)]
    [InlineData("Silvia kocht: Karpfen", 26, "Silvia kocht: Karpfen", 30, false)] // shown again
    [InlineData("Silvia kocht", null, "Silvia kocht", 30, false)]
    public void IsOther_ShouldLookAtTheDay_WhenAnEpisodeIsOnlyCalledLikeItsSeries(string title, int? day, string otherTitle, int? otherDay, bool expected)
    {
        // Arrange
        static Programme Create(string title, int? day) => Programme.Of(new MediaMetadata
        {
            Channel = "ORF",
            WebsiteUrl = $"https://on.orf.at/{title}/{day}",
            DurationSeconds = 1470,
            OriginalTopic = "Silvia kocht",
            OriginalTitle = title,
            Language = "deu",
            HasSignLanguage = title.Contains("Gebärden", StringComparison.Ordinal),
            Timestamp = day is null ? null : new DateTimeOffset(2026, 11, day.Value, 23, 30, 0, TimeSpan.Zero),
        })!;
        var (programme, other) = (Create(title, day), Create(otherTitle, otherDay) with { Number = "other" });

        // Act & Assert
        Assert.Equal(expected, programme.IsOther(other));
        Assert.Equal(expected, other.IsOther(programme));
    }

    [Theory]
    [InlineData("https://www.arte.tv/de/videos/084085-282-A/rendezvous-kultur/", "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/a/de/XQ/084085-282-B.m3u8", "084085-282-A")]
    [InlineData(null, "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/a/de/XQ/084085-282-A.m3u8", "084085-282-A")] // from before the plugin noted the page
    [InlineData(null, "https://arteptweb-a.akamaihd.net/am/ptweb/084000/084000/084085-282-A_SQ_0_VA-STA_1.mp4", "084085-282-A")]
    [InlineData(null, "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/a/de/XQ/084085-282-B.m3u8", null)] // the letter of the page is mostly another one then
    [InlineData(null, "https://example.org/084085-282-A.m3u8", null)]
    [InlineData("https://www.zdf.de/filme/ente-100.html", "https://rodlzdf-a.akamaihd.net/ente.mp4", "https://www.zdf.de/filme/ente-100.html")]
    [InlineData(null, "", null)]
    public void Of_ShouldReadTheProgramme_FromTheNoteInTheFile(string? page, string video, string? expected)
    {
        // Act
        var programme = Programme.Of(new MediaMetadata { Channel = "ZDF", WebsiteUrl = page, DownloadUrl = video, DurationSeconds = 130 });

        // Assert
        Assert.Equal(expected, programme?.Number);
        Assert.Equal(expected is null ? null : 130, programme?.Duration.TotalSeconds);
    }

    [Theory]
    [InlineData("https://www.arte.tv/de/videos/084085-282-A/rendezvous-kultur/", true)]
    [InlineData("https://www.zdf.de/filme/ente-100.html", null)] // two episodes with the same number are the same one
    public void Of_ShouldOnlyKnowEpisodesOfArte(string page, bool? expected)
    {
        // Act
        var programme = Programme.Of(new MediaMetadata { Channel = "ZDF", WebsiteUrl = page, SeasonNumber = 1, EpisodeNumber = 2 });

        // Assert
        Assert.Equal(expected, programme?.HasEpisodeNumber);
    }

    [Fact]
    public void Of_ShouldBeNull_WithoutANote() => Assert.Null(Programme.Of((MediaMetadata?)null));
}
