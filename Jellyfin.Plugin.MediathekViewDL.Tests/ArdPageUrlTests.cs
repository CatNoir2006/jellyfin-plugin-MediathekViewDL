using System.Text;
using Broadcasters.Api.Ard;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArdPageUrlTests
{
    private const string Main = "crid://mdr.de/sendung/282040/500253-480008";

    [Theory]
    [InlineData(Main, Main)]
    [InlineData(Main + "/audiodeskription", Main)]
    [InlineData(Main + "/gebaerdensprache", Main)]
    [InlineData("b946273a-4db3-4d8a-a39e-62ae989440c1/originalversion", "b946273a-4db3-4d8a-a39e-62ae989440c1")]
    [InlineData("crid://mdr.de/beitrag/interview", "crid://mdr.de/beitrag/interview")]
    public void GetProgramme_ShouldBeTheSame_ForAllPagesOfAProgramme(string page, string expected)
    {
        // Act
        var programme = ArdPageUrl.GetProgramme($"https://www.ardmediathek.de/video/{Encode(page)}");
        var withNames = ArdPageUrl.GetProgramme($"https://www.ardmediathek.de/video/in-aller-freundschaft/folge-1006/mdr/{Encode(page)}/");

        // Assert
        Assert.Equal((Encode(expected), Encode(expected)), (programme, withNames));
        Assert.Equal(programme, ArdPageUrl.GetProgramme(ArdPageUrl.GetAddress(programme!)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://www.ardmediathek.de/sendung/tatort/Y3JpZDovL2Rhc2Vyc3RlLmRlL3RhdG9ydA")]
    [InlineData("https://www.arte.tv/de/videos/129848-012-A/beforeigners/")]
    [InlineData("https://www.zdf.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL3RhdG9ydA")]
    public void GetProgramme_ShouldBeNull_ForOtherPages(string? url)
    {
        // Act & Assert
        Assert.Null(ArdPageUrl.GetProgramme(url));
    }

    [Fact]
    public void GetProgramme_ShouldKeepAnId_ItCannotRead()
    {
        // Act & Assert
        Assert.Equal("not-base64!", ArdPageUrl.GetProgramme("https://www.ardmediathek.de/video/not-base64!"));
    }

    private static string Encode(string name) => Convert.ToBase64String(Encoding.UTF8.GetBytes(name)).TrimEnd('=');
}
