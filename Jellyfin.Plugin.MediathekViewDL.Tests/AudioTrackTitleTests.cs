using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class AudioTrackTitleTests
{
    [Theory]
    [InlineData(true, false, "Audiodeskription")]
    [InlineData(false, true, "Klare Sprache")]
    [InlineData(false, false, null)]
    public void For_ShouldNameAudioDescriptionAndClearLanguage(bool audioDescription, bool clearLanguage, string? expected)
    {
        // Arrange
        var videoInfo = new VideoInfo { HasAudiodescription = audioDescription, HasClearLanguage = clearLanguage };

        // Act
        var title = AudioTrackTitle.For(videoInfo);

        // Assert
        Assert.Equal(expected, title);
    }
}
