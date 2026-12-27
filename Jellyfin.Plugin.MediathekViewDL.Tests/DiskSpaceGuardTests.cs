using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediaBrowser.Controller;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class DiskSpaceGuardTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("disk-space");
    private readonly string _library;
    private readonly string _temporary;
    private readonly TestGuard _guard;
    private readonly DownloadItem _item;
    private readonly PluginConfiguration _configuration;

    public DiskSpaceGuardTests()
    {
        _library = _root.CreateSubdirectory("library").FullName;
        _temporary = _root.CreateSubdirectory("temporary").FullName;
        _item = new DownloadItem { DestinationPath = Path.Combine(_library, "Film.mkv") };

        _configuration = new PluginConfiguration { Paths = { TempDownloadPath = _temporary }, Download = { MinFreeDiskSpaceBytes = 2 * GB } };
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);
        _guard = new TestGuard(configurationMock.Object) { CheckInterval = TimeSpan.FromMilliseconds(10), TimeToRecover = TimeSpan.FromHours(1) };
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(10.0, 10.0, 5.0, null)]
    [InlineData(7.0, 7.0, 5.0, null)] // just enough
    [InlineData(6.9, 10.0, 5.0, "library")]
    [InlineData(10.0, 6.9, 5.0, "temporary")] // another drive
    [InlineData(2.0, 2.0, null, null)] // size unknown, only the reserve counts
    [InlineData(1.9, 10.0, null, "library")]
    [InlineData(null, null, 5.0, null)] // nothing known about the drive, and the user allows that
    [InlineData(null, 1.0, 5.0, "temporary")]
    public void FindShortage_ShouldKeepTheReserveFree(double? library, double? temporary, double? size, string? expectedDirectory)
    {
        // Arrange
        _configuration.Maintenance.AllowDownloadOnUnknownDiskSpace = true;
        _guard.Free[_library] = ToBytes(library);
        _guard.Free[_temporary] = ToBytes(temporary);

        // Act
        var shortage = _guard.FindShortage(_item, ToBytes(size));

        // Assert
        if (expectedDirectory is null)
        {
            Assert.Null(shortage);
        }
        else
        {
            Assert.Contains(Path.Combine(_root.FullName, expectedDirectory), shortage, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null, 10.0, "library")]
    [InlineData(10.0, null, "temporary")]
    [InlineData(10.0, 10.0, null)]
    public void FindShortage_ShouldRefuseADriveWithUnknownSpace_UnlessTheUserAllowsIt(double? library, double? temporary, string? expectedDirectory)
    {
        // Arrange
        _guard.Free[_library] = ToBytes(library);
        _guard.Free[_temporary] = ToBytes(temporary);

        // Act
        var shortage = _guard.FindShortage(_item, GB);

        // Assert
        Assert.Equal(expectedDirectory is null ? null : DiskSpaceGuard.DescribeUnknownSpace(Path.Combine(_root.FullName, expectedDirectory)), shortage);
    }

    [Fact]
    public void FindShortage_ShouldNameTheNumbers()
    {
        // Arrange
        _guard.Free[_library] = _guard.Free[_temporary] = (long)(3.5 * GB);

        // Act
        var withSize = _guard.FindShortage(_item, 4 * GB);
        _guard.Free[_library] = _guard.Free[_temporary] = GB;
        var withoutSize = _guard.FindShortage(_item, null);

        // Assert
        Assert.EndsWith(": 3,50 GB frei, benötigt werden 4,00 GB für das Video und 2,00 GB Reserve.", withSize, StringComparison.Ordinal);
        Assert.EndsWith(": 1,00 GB frei, benötigt werden 2,00 GB Reserve.", withoutSize, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watch_ShouldStopTheDownload_WhenTheSpaceRunsOut()
    {
        // Arrange
        _guard.Free[_library] = _guard.Free[_temporary] = 3 * GB;
        using var watch = _guard.Watch(_item, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(watch.Token.IsCancellationRequested);

        // Act
        _guard.Free[_temporary] = GB;

        // Assert
        await WaitForCancellationAsync(watch);
        Assert.Contains(_temporary, watch.Shortage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watch_ShouldStopOnlyOneOfSeveralDownloads_UntilItsSpaceIsFree()
    {
        // Arrange
        _guard.Free[_library] = _guard.Free[_temporary] = GB;
        using var first = _guard.Watch(_item, CancellationToken.None);
        using var second = _guard.Watch(_item, CancellationToken.None);

        // Act
        await Task.Delay(300);

        // Assert: the other one waits
        Assert.Single(new[] { first, second }, watch => watch.Token.IsCancellationRequested);

        // Act: it did not help
        _guard.TimeToRecover = TimeSpan.Zero;

        // Assert
        await WaitForCancellationAsync(first);
        await WaitForCancellationAsync(second);
    }

    [Theory]
    [InlineData(1.9, 0.0, "temporary")] // never both almost full: a check between the two changes below would name the other one
    [InlineData(1.9, 0.9, "temporary")]
    [InlineData(0.9, 1.9, "library")]
    [InlineData(10.0, 0.9, "temporary")] // only the other drive is full
    public async Task Watch_ShouldStopTheNextDownloadAtOnce_WhenTheDiskIsAlmostFull(double library, double temporary, string expectedDirectory)
    {
        // Arrange: a little is missing, one download is stopped
        _guard.Free[_library] = _guard.Free[_temporary] = ToBytes(1.9);
        using var first = _guard.Watch(_item, CancellationToken.None);
        await WaitForCancellationAsync(first);
        using var second = _guard.Watch(_item, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(second.Token.IsCancellationRequested);

        // Act: that did not help, less than half of the reserve is left
        _guard.Free[_library] = ToBytes(library);
        _guard.Free[_temporary] = ToBytes(temporary);

        // Assert: it does not wait for an hour
        await WaitForCancellationAsync(second);
        Assert.Contains(Path.Combine(_root.FullName, expectedDirectory), second.Shortage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watch_ShouldGoOn_WhenTheSpaceIsUnknownOrCannotBeRead()
    {
        // Arrange
        _guard.Free[_library] = _guard.Free[_temporary] = null;
        using var unknown = _guard.Watch(_item, CancellationToken.None);
        await Task.Delay(50);

        // Act
        _guard.Error = new IOException("gone");
        await Task.Delay(100);

        // Assert
        Assert.False(unknown.Token.IsCancellationRequested);
        Assert.Null(unknown.Shortage);
    }

    [Fact]
    public async Task Watch_ShouldPassOnACancellation_AndEndWithTheDownload()
    {
        // Arrange
        _guard.Free[_library] = _guard.Free[_temporary] = 3 * GB;
        using var cancellation = new CancellationTokenSource();
        var watch = _guard.Watch(_item, cancellation.Token);

        // Act
        await cancellation.CancelAsync();
        var isCancelled = watch.Token.IsCancellationRequested;
        watch.Dispose();
        _guard.Free[_library] = 0;
        await Task.Delay(100);

        // Assert
        Assert.True(isCancelled);
        Assert.Null(watch.Shortage);
    }

    [Fact]
    public void RegisterServices_ShouldShareTheGuard()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Assert: otherwise all downloads stop at once
        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, service => service.ServiceType == typeof(IDiskSpaceGuard)).Lifetime);
    }

    private static long? ToBytes(double? gigabytes) => gigabytes is null ? null : (long)(gigabytes.Value * GB);

    private static async Task WaitForCancellationAsync(DiskSpaceWatch watch)
    {
        for (var i = 0; i < 500 && !watch.Token.IsCancellationRequested; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(watch.Token.IsCancellationRequested);
    }

    private sealed class TestGuard(IConfigurationProvider configurationProvider)
        : DiskSpaceGuard(configurationProvider, Mock.Of<IServerApplicationPaths>(), Mock.Of<ILogger<DiskSpaceGuard>>())
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, long?> Free { get; } = new();

        public Exception? Error { get; set; }

        protected override long? GetFreeSpace(string directory) => Error is null ? Free[directory] : throw Error;
    }
}
