using Jellyfin.Plugin.MediathekViewDL.Data;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Jellyfin creates some services before the plugin, while <see cref="Plugin.Instance"/> is still null. If one of them fails, the
/// whole server does not start.
/// </summary>
public sealed class ServerStartTests : IDisposable
{
    private readonly ServiceProvider _services;

    public ServerStartTests()
    {
        var services = new ServiceCollection();
        services.AddLogging().AddMemoryCache();
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());

        // Jellyfin's own services
        var known = services.Select(service => service.ServiceType).ToHashSet();
        var needed = typeof(Plugin).Assembly.GetTypes()
            .SelectMany(type => type.GetConstructors())
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Where(type => type.IsInterface && type.Namespace?.StartsWith("MediaBrowser", StringComparison.Ordinal) == true && known.Add(type));
        foreach (var type in needed.ToList())
        {
            services.AddSingleton(type, ((Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!).Object);
        }

        _services = services.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    [Theory]
    [InlineData(typeof(IChannel))]
    [InlineData(typeof(ISubtitleProvider))]
    [InlineData(typeof(ITunerHost))]
    [InlineData(typeof(IListingsProvider))]
    public void Services_ShouldNotNeedThePlugin(Type type)
    {
        // Arrange
        Assert.Null(Plugin.Instance);

        // Act & Assert
        Assert.NotEmpty(_services.GetServices(type));
    }

    [Fact]
    public void History_ShouldBeASingleInstance()
    {
        // Act & Assert: otherwise two versions could each add their own episode
        Assert.Same(_services.GetRequiredService<IDownloadHistoryRepository>(), _services.GetRequiredService<IDownloadHistoryRepository>());
    }
}
