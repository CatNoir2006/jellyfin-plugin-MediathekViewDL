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
}
