using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Xunit;
using Moq;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class VideoParserTests
{
    private readonly Mock<ILogger<VideoParser>> _mockLogger;
    private readonly Mock<LanguageDetectionService> _mockLanguageDetectionService;
    private readonly VideoParser _videoParser;

    public VideoParserTests()
    {
        _mockLogger = new Mock<ILogger<VideoParser>>();
        // LanguageDetectionService has a parameterless constructor
        _mockLanguageDetectionService = new Mock<LanguageDetectionService>();

        _videoParser = new VideoParser(_mockLogger.Object, _mockLanguageDetectionService.Object);

        // Setup default behavior for the language detection mock
        _mockLanguageDetectionService.Setup(s => s.DetectLanguage(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string title, string _) =>
            {
                var cleaned = title.Replace("(Englisch)", "").Trim();
                return new LanguageDetectionResult { LanguageCode = "de", CleanedTitle = cleaned };
            });
    }

    [Theory]
    [InlineData("Teamgeist - Unser Weg", "Teamgeist - Unser Weg (6/8)", "Teamgeist - Unser Weg (6/8)")]
    [InlineData("Beforeigners - Mörderische Zeiten", "Beforeigners - Mörderische Zeiten - (1/6)", "Beforeigners - Mörderische Zeiten - (1/6)")]
    [InlineData("Meine unbekannte Familie", "Meine unbekannte Familie (6/6) (S04/E06)", "Meine unbekannte Familie (6/6)")]
    [InlineData("Zur Sache Rheinland-Pfalz", "Zur Sache Rheinland-Pfalz!", "Zur Sache Rheinland-Pfalz!")]
    [InlineData("Teamgeist - Unser Weg", "Teamgeist - Unser Weg (6_8)", "Teamgeist - Unser Weg (6 8)")] // file name
    public void ParseVideoInfo_ShouldKeepTheSeriesName_WhenThereIsNoOtherTitle(string topic, string title, string expectedTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(topic, title);

        // Assert
        Assert.Equal(expectedTitle, result!.Title);
    }

    [Theory]
    // The series name is part of a word
    [InlineData("Krause", "Krauses Fest", "Krauses Fest")]
    [InlineData("Frühling", "Frühlingskinder (S02/E01)", "Frühlingskinder")]
    // No separator: the title goes on
    [InlineData("Hirschhausen", "Hirschhausen und die Deepfake-Mafia", "Hirschhausen und die Deepfake-Mafia")]
    [InlineData("Riverboat", "Riverboat vom 11. Dezember", "Riverboat vom 11. Dezember")]
    // Nothing but a date, a time or a part is left
    [InlineData("KiDS Adventkalender", "KiDS Adventkalender: 24. Dezember", "KiDS Adventkalender: 24. Dezember")]
    [InlineData("SR info", "SR info - 18.00 Uhr", "SR info - 18.00 Uhr")]
    [InlineData("Sturm der Liebe", "Sturm der Liebe: Teil 4693", "Sturm der Liebe: Teil 4693")]
    [InlineData("Being Sven Hannawald", "Being Sven Hannawald | Trailer", "Being Sven Hannawald | Trailer")]
    public void ParseVideoInfo_ShouldKeepTheSeriesName_WhenItBelongsToTheTitle(string topic, string title, string expectedTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(topic, title);

        // Assert
        Assert.Equal(expectedTitle, result!.Title);
    }

    [Theory]
    [InlineData("James Bond 007", "James Bond 007 - Skyfall", "Skyfall")]
    [InlineData("Polizeiruf 110", "Polizeiruf 110: Stalker", "Stalker")]
    [InlineData("Lieselotte", "Lieselotte lauert (S01/E01)", "lauert")] // episodes have a folder of their own
    [InlineData("Landesschau", "Landesschau vom 1.6.2026", "vom 1.6.2026")]
    [InlineData("Unterwegs!", "Unterwegs!Spezial: Rom", "Spezial: Rom")]
    [InlineData("Hungry", "Hungry - (3/6) - Crush", "(3/6) - Crush")]
    [InlineData("aktueller bericht", "aktueller bericht (21.12.2026)", "(21.12.2026)")]
    [InlineData("Rund um den Michel", "Rund um den Michel | 22.02.2026", "22.02.2026")]
    [InlineData("Alles, was ich dir geben will", "Folge 5: 1994 (S01/E05)", "1994")]
    [InlineData("Game Two", "Game Two #382 (S2025/E23)", "#382")]
    [InlineData("Unter anderen Umständen", "Unter anderen Umständen (S01/E01)", "Unter anderen Umständen (S01/E01)")]
    public void ParseVideoInfo_ShouldStillRemoveTheSeriesName_WhenATitleRemains(string topic, string title, string expectedTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(topic, title);

        // Assert
        Assert.Equal(expectedTitle, result!.Title);
    }

    [Theory]
    [InlineData("Interview zu Folge 448 \"Ungeduld\" mit Jakob D’Aprile")]
    [InlineData("Die Kanzlei I Interview Catherine Bode zu Folge 80 + 81")]
    [InlineData("Der Wildangler aus Folge 3 im Interview")]
    [InlineData("Interview mit Fred Zinnemann (1961)")]
    [InlineData("11. Etappe - Sieger Jonas Abrahamsen im Interview")]
    [InlineData("Behind the Scenes zu Folge 461 \"Miteinander\"")]
    [InlineData("Making-of zur Folge 2000: Der Dreh in Wien")]
    [InlineData("Outtakes aus Folge 1670")]
    [InlineData("Making-of Folge 82: Der Unbestechliche")]
    [InlineData("Making of Folge 82: Der Unbestechliche")]
    [InlineData("Rückblick: Folge 59 - Unterwegs zu Hause")]
    [InlineData("Rückblick Folge 9 - Es ist wie es ist")]
    [InlineData("Vorschau Folge 1746 \"Zum letzten Mal\"")]
    [InlineData("Vorschau: Folge 1")]
    [InlineData("Behind the Scenes zu Folge 446 \"Vorurteil\" (2)")]
    [InlineData("Outtakes | Folge 1: Schweres Erbe")]
    [InlineData("Outtakes: Folge 1")]
    [InlineData("Outtakes Folge 1")]
    [InlineData("Schloss Einstein: Outtakes (1)")]
    [InlineData("Outtakes: Wenn's mal schief geht - Pannen beim Dreh (2020)")]
    [InlineData("18. \"Sturm der Liebe\"-Geburtstag: Best-of Outtakes – Teil 1")]
    public void ParseVideoInfo_ShouldNotTakeTheNumberOfAnotherEpisode(string title)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", title);

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.AbsoluteEpisodeNumber);
        Assert.False(result.IsShow);
        Assert.Equal(title, result.Title);
    }

    [Theory]
    [InlineData("Folge 1/51: An Interview", 1, null)]
    [InlineData("Das große Infantino Interview // Faking Katar Folge 4", 4, null)]
    [InlineData("Folge 12: Neues aus Folge 11", 12, null)]
    [InlineData("Neues aus Folge 11 - Folge 12", 12, null)]
    [InlineData("Making of - Folge 1 - Once in a Lifetime", 1, null)] // the dash sets the number apart
    [InlineData("Outtakes - Folge 1", 1, null)]
    [InlineData("Folge 1: Outtakes", 1, null)]
    [InlineData("Outtakes der ersten Staffel (Staffel 1, Folge 11)", null, 11)]
    [InlineData("\"Making-of\" - Folge 12", 12, null)]
    [InlineData("Making of \"Lindenstraße\" Folge 1700", 1700, null)]
    [InlineData("Sailing To The Games 2026 Folge 6, Highlights", 6, null)] // no season 2026
    [InlineData("Sommerstaffel 3, Folge 5", null, 5)]
    [InlineData("Making Of: All Female Cypher (Staffel 1, Folge 7)", null, 7)]
    [InlineData("Chantez-vous Suisse: Ein Rückblick (Staffel 1, Folge 2)", null, 2)]
    [InlineData("Die absoluten Highlights aus Folge 3 (S01/E11)", null, 11)]
    public void ParseVideoInfo_ShouldTakeItsOwnNumber_NextToThatOfAnotherEpisode(string title, int? expectedAbsolute, int? expectedEpisode)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", title);

        // Assert
        Assert.NotNull(result);
        Assert.Equal((expectedAbsolute, expectedEpisode, true), (result.AbsoluteEpisodeNumber, result.EpisodeNumber, result.IsShow));
    }

    [Fact]
    public void ParseVideoInfo_ShouldNotCutTheNumberOffTheRestOfAWord()
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", "Folge 12a: Der Anhang");

        // Assert
        Assert.Null(result?.AbsoluteEpisodeNumber);
    }

    [Fact]
    public void ParseVideoInfo_ShouldTakeItsOwnNumber_WhenTheTitleNamesItTwice()
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", "Folge 7: Making Of - Die Saat (S01/E07)");

        // Assert
        Assert.NotNull(result);
        Assert.Equal((1, 7, 7), (result.SeasonNumber, result.EpisodeNumber, result.AbsoluteEpisodeNumber));
    }

    [Theory]
    [InlineData("Das Finale der 4x100-Meter-Staffel der Frauen")]
    [InlineData("Wechselfehler: 4x100-m-Staffel scheitert im Vorlauf")]
    [InlineData("Der Vorlauf der deutschen 4x100 Meter Staffel der Frauen")]
    [InlineData("4 x 400 m der Männer")]
    [InlineData("4x100m")]
    [InlineData("4x100-Frauenstaffel holt am Schlusstag der U23-EM Silber")]
    [InlineData("4x7,5-km-Staffel der Herren komplett")]
    [InlineData("3x3 Basketball: Hannover hat erstes deutsches Profi-Damen-Team")]
    [InlineData("Das kleine 1x1 der Artenkunde")]
    [InlineData("Mein Video 1920x1080")] // file name
    [InlineData("Mein Video DD5.1 x264")]
    public void ParseVideoInfo_ShouldNotTakeAProductForSeasonAndEpisode(string title)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Leichtathletik", title);

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.SeasonNumber);
        Assert.Null(result.EpisodeNumber);
        Assert.Equal(title, result.Title);
    }

    [Theory]
    [InlineData("Am Limit (S02/E03)", "Am Limit", 2, 3, null)]
    [InlineData("Am Limit (S02/E03) (Englisch)", "Am Limit", 2, 3, null)]
    [InlineData("Folge 168: Lehrer sind auch nur Menschen (S11/E04)", "Lehrer sind auch nur Menschen", 11, 4, null)]
    [InlineData("Folge 178: Im Auftrag des Teufels (S12/E02)", "Im Auftrag des Teufels", 12, 2, null)]
    [InlineData("Folge 8: Score Null (S02/E08)", "Score Null", 2, 8, null)]
    [InlineData("Folge 37: Schatten der Vergangenheit (S04/E13)", "Schatten der Vergangenheit", 4, 13, null)]
    [InlineData("Leo und die explodierenden Melonen (S01/E31)", "Leo und die explodierenden Melonen", 1, 31, null)]
    [InlineData("Leo und der Drachenflieger (S01/E28)", "Leo und der Drachenflieger", 1, 28, null)]
    [InlineData("Heinz (S01/E08)", "Heinz", 1, 8, null)]
    [InlineData("Magie außer Kontrolle (S02/E18)", "Magie außer Kontrolle", 2, 18, null)]
    [InlineData("Wo ist er? (S02/E06)", "Wo ist er?", 2, 6, null)]
    [InlineData("Schulprojekt: Mord (S01/E01)", "Schulprojekt: Mord", 1, 1, null)]
    [InlineData("Von der Metzgerei zum Märchenschloss – (Staffel 9, Folge 3)", "Von der Metzgerei zum Märchenschloss", 9, 3, null)]
    [InlineData("Märchenprinz (S13/E04)", "Märchenprinz", 13, 4, null)]
    [InlineData("Nutella: Das grüne Märchen von Ferrero - Greenwashed? (S2025/E02)", "Nutella: Das grüne Märchen von Ferrero - Greenwashed?", 2025, 2, null)]
    // Additional supported formats (Verbose, etc.)
    [InlineData("My Episode S01 E05", "My Episode", 1, 5, null)]
    [InlineData("My Episode s01 e05", "My Episode", 1, 5, null)]
    [InlineData("My Episode Staffel 1, Folge 5", "My Episode", 1, 5, null)]
    [InlineData("My Episode (Staffel 1, Folge 5)", "My Episode", 1, 5, null)]
    [InlineData("S03_E01 - Abwärts", "Abwärts", 3, 1, null)]
    [InlineData("Meine unbekannte Familie (6/6) (S04/E06)", "Meine unbekannte Familie (6/6)", 4, 6, null)]
    public void ParseVideoInfo_ShouldParseNormalNumbering(string title, string expectedEpisodeTitle, int expectedSeason, int expectedEpisode, string? subscriptionName)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(subscriptionName, title);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsShow);
        Assert.Equal(expectedSeason, result.SeasonNumber);
        Assert.Equal(expectedEpisode, result.EpisodeNumber);
        Assert.Equal(expectedEpisodeTitle, result.Title, ignoreCase: true);
    }

    [Theory]
    [InlineData("Nix für die Katz · 13.06.13 | Folge 1135", null, 1135, "Nix für die Katz")]
    [InlineData("98. Gefangene von Avalon", null, 98, "Gefangene von Avalon")]
    [InlineData("94. Iwein der Schreckliche", null, 94, "Iwein der Schreckliche")]
    [InlineData("3. Anziehungskräfte", null, 3, "Anziehungskräfte")]
    [InlineData("Folge 52: Akte Waschbär", null, 52, "Akte Waschbär")]
    [InlineData("Alles im Einklang (157)", null, 157, "Alles im Einklang")]
    [InlineData("Der Erlkönig (152)", null, 152, "Der Erlkönig")]
    [InlineData("Gnadenbrot (253)", null, 253, "Gnadenbrot")]
    [InlineData("34. Ungewohnte Zaubertricks (Hörfassung)", null, 34, "Ungewohnte Zaubertricks")]
    [InlineData("52. Verhexter Zauber (2)", null, 52, "Verhexter Zauber (2)")]
    [InlineData("51. Verhexter Zauber (1)", null, 51, "Verhexter Zauber (1)")]
    [InlineData("12. Zwillingszauber (1)", null, 12, "Zwillingszauber (1)")]
    public void ParseVideoInfo_ShouldParseAbsoluteNumbering(string title, string? subscriptionName, int expectedAbsolute, string expectedEpisodeTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(subscriptionName, title);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsShow);
        Assert.Null(result.SeasonNumber);
        Assert.Null(result.EpisodeNumber);
        Assert.Equal(expectedAbsolute, result.AbsoluteEpisodeNumber);
        Assert.Equal(expectedEpisodeTitle, result.Title, ignoreCase: true);
    }

    [Theory]
    [InlineData("Der Weg zurück (2) (S16/E08)", 2, "Der Weg zurück")]
    [InlineData("Der Weg zurück (1) (S16/E08) (Audiodeskription)", 1, "Der Weg zurück")]
    [InlineData("Verhängnisvolle Liebe (2) - Nach dem Roman von Nina Darnton (S01/E02)", 2, "Verhängnisvolle Liebe - Nach dem Roman von Nina Darnton")]
    [InlineData("Sturm 2 (1) (S02/E01)", 1, "Sturm 2")]
    // The names of the plugin's own files
    [InlineData("S16E08 - Der Weg zurück - part2", 2, "Der Weg zurück")]
    [InlineData("S16E08 - Der Weg zurück - part2 [AD]", 2, "Der Weg zurück")]
    public void ParseVideoInfo_ShouldReadPartOfSplitEpisode(string title, int expectedPart, string expectedEpisodeTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", title);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(expectedPart, result.PartNumber);
        Assert.Null(result.AbsoluteEpisodeNumber);
        Assert.Equal(expectedEpisodeTitle, result.Title);
    }

    [Theory]
    [InlineData("Bleiben oder Gehen (106) (S09/E02)", 106)] // counts through all seasons
    [InlineData("Finja (5), entführt (S16/E05)", 5)] // her age
    [InlineData("Alles im Einklang (7)", 7)] // no season and episode next to it
    [InlineData("Meine unbekannte Familie (6/6) (S04/E06)", null)]
    [InlineData("Am Limit (S02/E03)", null)]
    public void ParseVideoInfo_ShouldNotTakeOtherNumbersForAPart(string title, int? expectedAbsolute)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", title);

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.PartNumber);
        Assert.Equal(expectedAbsolute, result.AbsoluteEpisodeNumber);
    }

    [Theory]
    [InlineData("Alles im Einklang (157) - Audiodeskription", null, true, false, "Alles im Einklang")]
    [InlineData("Der Erlkönig (152) - Audiodeskription", null, true, false, "Der Erlkönig")]
    [InlineData("Gnadenbrot (253) (Audiodeskription)", null, true, false, "Gnadenbrot")]
    [InlineData("Magie außer Kontrolle (S02/E18) (Audiodeskription)", null, true, false, "Magie außer Kontrolle")]
    [InlineData("Wo ist er? (S02/E06) (Audiodeskription)", null, true, false, "Wo ist er?")]
    [InlineData("34. Ungewohnte Zaubertricks (Hörfassung)", null, true, false, "Ungewohnte Zaubertricks")]
    [InlineData("Hans im Glück (Audiodeskription)", null, true, false, "Hans im Glück")]
    [InlineData("Vom Fischer und seiner Frau (Gebärdensprache)", null, false, true, "Vom Fischer und seiner Frau")]
    [InlineData("König Drosselbart (Audiodeskription)", null, true, false, "König Drosselbart")]
    [InlineData("Helene, die wahre Braut (Gebärdensprache)", null, false, true, "Helene, die wahre Braut")]
    [InlineData("Der Schweinehirt (Audiodeskription)", null, true, false, "Der Schweinehirt")]
    [InlineData("Das Märchen von der silbernen Brücke (Audiodeskription)", null, true, false, "Das Märchen von der silbernen Brücke")]
    [InlineData("Von der Metzgerei zum Märchenschloss – (Staffel 9, Folge 3) (Audiodeskription)", null, true, false, "Von der Metzgerei zum Märchenschloss")]
    [InlineData("Märchenprinz (S13/E04) (Audiodeskription)", null, true, false, "Märchenprinz")]
    [InlineData("Das Märchen vom Frosch und der goldenen Kugel (Hörfassung)", null, true, false, "Das Märchen vom Frosch und der goldenen Kugel")]
    // Titles without numbers or features but need cleaning/subscription removal
    [InlineData("Arrietty und die wundersame Welt der Borger", null, false, false, "Arrietty und die wundersame Welt der Borger")]
    [InlineData("u.a. Deutschlandtag der Jungen Union (JU) mit Friedrich Merz (CDU, Bundeskanzler)", null, false, false, "u.a. Deutschlandtag der Jungen Union (JU) mit Friedrich Merz (CDU, Bundeskanzler)")]
    [InlineData("Gartenreise: Vielfältige Gartenkunst in Dänemark", null, false, false, "Gartenreise: Vielfältige Gartenkunst in Dänemark")]
    [InlineData("Knochenjob Neuschwanstein: 24 Stunden hinter den Kulissen des Märchenschlosses", null, false, false, "Knochenjob Neuschwanstein: 24 Stunden hinter den Kulissen des Märchenschlosses")]
    [InlineData("Hladun/Lazarenko vollenden Märchen – Mol/Sörum mit 5. EM-Titel", null, false, false, "Hladun/Lazarenko vollenden Märchen – Mol/Sörum mit 5. EM-Titel")]
    public void ParseVideoInfo_ShouldDetectFeaturesAndCleanTitle(string title, string? subscriptionName, bool hasAd, bool hasGs, string expectedEpisodeTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(subscriptionName, title);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(hasAd, result.HasAudiodescription);
        Assert.Equal(hasGs, result.HasSignLanguage);
        Assert.Equal(expectedEpisodeTitle, result.Title, ignoreCase: true);
    }

    // This test calls the private method indirectly via the public ParseVideoInfo
    // to ensure the tag cleaning happens as expected within the overall flow.

    [Theory]
    [InlineData("Cooler Film (Trailer)", true, false, "Cooler Film (Trailer)")]
    [InlineData("Trailer: Neuer Film", true, false, "Trailer: Neuer Film")]
    [InlineData("Spannendes Interview", false, true, "Spannendes Interview")]
    [InlineData("Interview: Ein Star packt aus", false, true, "Interview: Ein Star packt aus")]
    public void ParseVideoInfo_ShouldDetectTypeAndKeepTag(string title, bool isTrailer, bool isInterview, string expectedTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo(null, title);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(isTrailer, result.IsTrailer);
        Assert.Equal(isInterview, result.IsInterview);
        Assert.Equal(expectedTitle, result.Title, ignoreCase: true);
    }

    [Theory]
    [InlineData("Trailer zur Folge 1159: Kleine Risse (S29/E29)", 29, "Trailer zur Folge 1159: Kleine Risse")]
    [InlineData("Trailer zur Folge 1121: Weil Weihnachten ist", null, "Trailer zur Folge 1121: Weil Weihnachten ist")]
    [InlineData("Trailer: Der See des Vergessens (1)", null, "Trailer: Der See des Vergessens (1)")]
    [InlineData("Trailer: Babylon Berlin Staffel 5", 5, "Trailer: Babylon Berlin Staffel 5")]
    [InlineData("Trailer: Parlament | Ab 06.08.2026", null, "Trailer: Parlament | Ab 06.08.2026")]
    [InlineData("Darum geht's in Staffel 4", 4, "Darum geht's in Staffel 4")]
    public void ParseVideoInfo_ShouldNotTakeATrailerForAnEpisode(string title, int? expectedSeason, string expectedTitle)
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Serie", title);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsTrailer);
        Assert.False(result.IsShow);
        Assert.Equal(expectedSeason, result.SeasonNumber);
        Assert.Null(result.EpisodeNumber);
        Assert.Null(result.AbsoluteEpisodeNumber);
        Assert.Equal(expectedTitle, result.Title);
    }

    [Fact]
    public void ParseVideoInfo_ShouldReadEpisodes_OfTheSeriesTrailerAt()
    {
        // Act
        var result = _videoParser.ParseVideoInfo("Trailer.AT", "Trailer.AT: Folge 17");

        // Assert
        Assert.NotNull(result);
        Assert.False(result.IsTrailer);
        Assert.True(result.IsShow);
        Assert.Equal(17, result.AbsoluteEpisodeNumber);
    }

    [Theory]
    [InlineData("Folge 4 (S01/E04)", "Folge 4 (S01/E04)")]
    [InlineData("Folge 4 (S01/E04) (Audiodeskription)", "Folge 4 (S01/E04)")]
    [InlineData("Folge 4 (S01/E04) (Originalversion)", "Folge 4 (S01/E04)")]
    [InlineData("Folge 4 (S01/E04) (Gebärdensprache)", "Folge 4 (S01/E04)")]
    [InlineData("(Audiodeskription)", "(Audiodeskription)")]
    public void ParseVideoInfo_ShouldGiveAllVersionsTheSameTitle_WhenThereIsNothingButANumber(string title, string expected)
    {
        // Arrange
        var parser = new VideoParser(_mockLogger.Object, new LanguageDetectionService());

        // Act
        var result = parser.ParseVideoInfo("Das Licht", title);

        // Assert
        Assert.Equal(expected, result?.Title);
    }
}
