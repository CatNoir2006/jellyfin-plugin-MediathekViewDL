using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Tasks;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class TempFileCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MediathekViewDL_TempCleanup_{Guid.NewGuid():N}");
    private readonly Mock<IConfigurationProvider> _configProviderMock = new();
    private readonly Mock<IServerApplicationPaths> _appPathsMock = new();

    public TempFileCleanupTests()
    {
        Directory.CreateDirectory(_root);
        _appPathsMock.SetupGet(p => p.TempDirectory).Returns(Path.Combine(_root, "jellyfin-temp"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    [Fact]
    public async Task ExecuteAsync_ShouldDeleteLeftoversInTheDefaultShowAndMovieFolders()
    {
        // Arrange - subscriptions without a path of their own write to the defaults for shows and movies.
        var shows = Path.Combine(_root, "Serien");
        var movies = Path.Combine(_root, "Filme");
        var leftoverShow = Create(Path.Combine(shows, "Show", "Staffel 1", "0123abcd.mkv.mvdl-tmp"));
        var leftoverMovie = Create(Path.Combine(movies, "Film", "Film.deu.vtt.4567ef.mvdl-tmp"));
        var video = Create(Path.Combine(movies, "Film", "Film.mkv"));
        _configProviderMock.SetupGet(p => p.ConfigurationOrNull).Returns(new PluginConfiguration
        {
            Paths = new ConfigurationPaths { DefaultSubscriptionShowPath = shows, DefaultSubscriptionMoviePath = movies }
        });
        var task = new TempFileCleanup(new Mock<ILogger<TempFileCleanup>>().Object, _appPathsMock.Object, _configProviderMock.Object);

        // Act
        await task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.False(File.Exists(leftoverShow));
        Assert.False(File.Exists(leftoverMovie));
        Assert.True(File.Exists(video));
    }

    private static string Create(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }
}
