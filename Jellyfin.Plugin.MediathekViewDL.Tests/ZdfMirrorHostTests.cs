using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ZdfMirrorHostTests
{
    [Theory]
    [InlineData(
        "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_a1a2_6660k_p37v17.mp4",
        "https://rodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_a1a2_6660k_p37v17.mp4")]
    [InlineData(
        "https://rodlzdf-a.akamaihd.net/none/zdf/film_808k_p11v17.mp4",
        "https://nrodlzdf-a.akamaihd.net/none/zdf/film_808k_p11v17.mp4")]
    [InlineData(
        "https://NRODLZDF-a.akamaihd.net/de/zdf/film.mp4?token=a%20b",
        "https://rodlzdf-a.akamaihd.net/de/zdf/film.mp4?token=a%20b")]
    public void TryGetMirrorUrl_ShouldSwapTheZdfHost_AndKeepTheRestOfTheUrl(string url, string expected)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ZdfMirrorHost.TryGetMirrorUrl(url, out var mirrorUrl);

        // Assert
        Assert.True(found);
        Assert.Equal(expected, mirrorUrl);
    }

    [Theory]
    [InlineData("https://tvdlzdf-hbbtv-a.akamaihd.net/mp4/zdf/film.mp4")]
    [InlineData("https://mediandr-a.akamaihd.net//progressive/2017/0215/TV-20170215-1352-3400.hd.mp4")]
    [InlineData("https://example.com/rodlzdf-a.akamaihd.net/film.mp4")]
    [InlineData("not a url")]
    [InlineData(null)]
    public void TryGetMirrorUrl_ShouldReturnFalse_WhenTheUrlIsNotOnAZdfDownloadHost(string? url)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ZdfMirrorHost.TryGetMirrorUrl(url, out var mirrorUrl);

        // Assert
        Assert.False(found);
        Assert.Null(mirrorUrl);
    }
}
