using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArteVersionTests
{
    private const string Playlist = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/b4e381c5-ca97-413b-b214-450f6faefca4/";

    [Theory]
    [InlineData("VA-STA", "deu", "deu", false, false)]
    [InlineData("VA", "deu", null, false, false)]
    [InlineData("VOA-STMA", "deu", "deu", false, true)]
    [InlineData("VAAUD", "deu", null, true, false)]
    [InlineData("VF-STF", "fra", "fra", false, false)]
    [InlineData("VOF", "fra", null, false, true)]
    [InlineData("VOF-STA", "fra", "deu", false, true)]
    [InlineData("VFAUD", "fra", null, true, false)]
    [InlineData("VE%5BANG%5D-STE%5BANG%5D", "eng", "eng", false, false)]
    [InlineData("VE%5BESP%5D", "spa", null, false, false)]
    [InlineData("VOE[ITA]-STA", "ita", "deu", false, true)]
    [InlineData("VO", "und", null, false, true)]
    [InlineData("VO-STF", "und", "fra", false, true)]
    [InlineData("VO-STE%5BPOL%5D", "und", "pol", false, true)]
    [InlineData("VOEU[ALL]-STE[ROU]", "und", "ron", false, true)]
    [InlineData("VO-STE[LET]", "und", "und", false, true)]
    public void Parse_ShouldReadTheLanguages_FromThePlaylistAddress(string code, string language, string? subtitleLanguage, bool hasAudioDescription, bool isOriginal)
    {
        // Arrange
        var url = $"{Playlist}{code}/XQ+KS+CHEV1/129848-012-A.m3u8";

        // Act
        var version = ArteVersion.Parse(url);

        // Assert
        Assert.Equal(new ArteVersion(language, subtitleLanguage, hasAudioDescription, isOriginal), version);
    }

    [Theory]
    [InlineData("https://arteptweb-a.akamaihd.net/am/ptweb/127000/127700/127770-019-A_EQ_0_VE%5BESP%5D_10873746_MP4-1500_AMM-PTWEB-80962078456468_2nPcwExW2J.mp4", "spa")]
    [InlineData("https://arteconcert-a.akamaihd.net/am/concert/129000/129900/129940-002-A_EQ_0_VO-STE%5BPOL%5D_11157768_MP4-1500_AMM-CONCERT-NEXT-101223194619444_20PB3sZKljb.mp4", "und")]
    public void Parse_ShouldReadTheLanguage_FromTheFileName(string url, string language)
    {
        // Arrange (the URL is the input)

        // Act
        var version = ArteVersion.Parse(url);

        // Assert
        Assert.Equal(language, version?.Language);
    }

    [Theory]
    [InlineData(Playlist + "de/XQ+KS+CHEV1/113605-000-B.m3u8")] // the playlist with all languages
    [InlineData("https://example.org/VATER/video_V_1.mp4")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_ShouldReturnNull_WithoutAVersion(string? url)
    {
        // Arrange (the URL is the input)

        // Act
        var version = ArteVersion.Parse(url);

        // Assert
        Assert.Null(version);
    }

    [Theory]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/129848-012-A_st_VA-ALL_44083265_7889547_20261118054812.vtt", false)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/080150-003-A_st_VA-MAL_43517432_6309221.vtt", false)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/127443-007-A_st_VO-ALL_42903982_7778903.vtt", false)] // German for the original
    [InlineData("https://arte-cmafhls.akamaized.net/medias/129848-012-A_st_VF-FRA_44083265_8016580.vtt", true)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/080150-003-A_st_VF-MAL_43517432_6309221.vtt", true)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/129848-012-A_st_VO-ITA_44083265_7983144.vtt", true)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/106684-021-A_st_VF-MAL.vtt", true)]
    [InlineData("https://arte-cmafhls.akamaized.net/medias/106684-021-A_st_VO-ALL.vtt", false)]
    [InlineData("https://utstreaming.zdf.de/mtt/zdf/26/12/261223_sendung/1/untertitel.vtt", false)]
    [InlineData(null, false)]
    public void IsForeignSubtitle_ShouldOnlyKnowTheAddressesOfArte(string? url, bool expected)
    {
        // Arrange (the URL is the input)

        // Act
        var isForeign = ArteVersion.IsForeignSubtitle(url);

        // Assert
        Assert.Equal(expected, isForeign);
    }
}
