using Broadcasters.Api;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class AudioLanguageListTests
{
    [Theory]
    [InlineData(null, "eng", true)]
    [InlineData("", "fra", true)]
    [InlineData("deu|eng", "eng", true)]
    [InlineData("deu|eng", "fra", false)]
    [InlineData("eng", "deu", false)]
    [InlineData("de|en", "deu", true)]
    [InlineData("ger|fre", "fra", true)]
    [InlineData(" DEU |ENG", "eng", true)]
    [InlineData("deu", null, false)]
    [InlineData("deu|und", "und", true)]
    [InlineData(" |", "fra", true)]
    public void Allows_ShouldMatchTheNormalizedLanguage(string? configured, string? language, bool expected)
    {
        // Arrange
        var codes = configured?.Split('|');

        // Act
        var result = AudioLanguageList.Allows(codes, language);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("en", "eng")]
    [InlineData(" SV ", "swe")]
    [InlineData("is", "isl")]
    [InlineData("he", "heb")]
    [InlineData("ko", "kor")]
    [InlineData("hu", "hun")]
    [InlineData("no", "nor")]
    [InlineData("ice", "isl")]
    [InlineData("isl", "isl")]
    [InlineData("und", "und")]
    [InlineData("xx", "xx")] // no language
    public void Normalize_ShouldReturnTheThreeLetterCode(string code, string expected)
    {
        // Act
        var result = LanguageCode.Normalize(code);

        // Assert
        Assert.Equal(expected, result);
    }
}
