using System.Text;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class FFmpegServiceTests
{
    [Fact]
    public void CreateStartInfo_ShouldReadTheOutputAsUtf8()
    {
        // Act
        var startInfo = FFmpegService.CreateStartInfo("ffprobe", ["-i", "Tödliche Grüße.mkv"]);

        // Assert: elsewhere it is the default, but Windows would take the code page of the console
        Assert.Equal((Encoding.UTF8, Encoding.UTF8), (startInfo.StandardOutputEncoding, startInfo.StandardErrorEncoding));
        Assert.Equal(("ffprobe", true, true, false), (startInfo.FileName, startInfo.RedirectStandardOutput, startInfo.RedirectStandardError, startInfo.UseShellExecute));
        Assert.Equal(["-i", "Tödliche Grüße.mkv"], startInfo.ArgumentList);
    }
}
