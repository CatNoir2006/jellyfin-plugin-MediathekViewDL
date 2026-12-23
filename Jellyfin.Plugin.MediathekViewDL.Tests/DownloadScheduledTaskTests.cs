using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Tasks;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadScheduledTaskTests
{
    private readonly PluginConfiguration _configuration = new();
    private readonly Mock<IConfigurationProvider> _configurationMock = new();
    private readonly Mock<ISubscriptionProcessor> _processorMock = new();
    private readonly List<string> _processed = [];
    private readonly DownloadScheduledTask _task;

    public DownloadScheduledTaskTests()
    {
        foreach (var name in new[] { "Tatort", "Zerrissen", "Trailer.AT" })
        {
            _configuration.Subscriptions.Add(new Subscription { Id = Guid.NewGuid(), Name = name, IsEnabled = true });
        }

        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);
        _processorMock
            .Setup(x => x.ProcessSubscriptionAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .Callback((Subscription subscription, CancellationToken _) => _processed.Add(subscription.Name))
            .ReturnsAsync(0);
        _task = new DownloadScheduledTask(Mock.Of<ILogger<DownloadScheduledTask>>(), _processorMock.Object, _configurationMock.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldGoOnWithTheOthers_WhenOneSubscriptionFails()
    {
        // Arrange
        Fail("Zerrissen", new InvalidOperationException("broken"));

        // Act
        var act = () => _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert: Jellyfin still shows which one failed, and why
        var error = await Assert.ThrowsAsync<AggregateException>(act);
        Assert.StartsWith("Fehler bei diesen Abos: Zerrissen.", error.Message, StringComparison.Ordinal);
        Assert.Equal("broken", Assert.Single(error.InnerExceptions).Message);
        Assert.Equal(["Tatort", "Zerrissen", "Trailer.AT"], _processed);
        VerifyLastRunSaved(Times.Once());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotFail_WhenAllSubscriptionsWork()
    {
        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal(["Tatort", "Zerrissen", "Trailer.AT"], _processed);
        VerifyLastRunSaved(Times.Once());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldStop_WhenTheUserCancels()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        Fail("Zerrissen", new OperationCanceledException(), cancellation.Cancel);

        // Act
        var act = () => _task.ExecuteAsync(new Progress<double>(), cancellation.Token);

        // Assert
        await Assert.ThrowsAsync<OperationCanceledException>(act);
        Assert.Equal(["Tatort", "Zerrissen"], _processed);
        VerifyLastRunSaved(Times.Never());
    }

    private void Fail(string name, Exception error, Action? before = null) => _processorMock
        .Setup(x => x.ProcessSubscriptionAsync(It.Is<Subscription>(subscription => subscription.Name == name), It.IsAny<CancellationToken>()))
        .Callback(() =>
        {
            _processed.Add(name);
            before?.Invoke();
        })
        .ThrowsAsync(error);

    private void VerifyLastRunSaved(Times times) => _configurationMock.Verify(x => x.TryUpdate(It.Is<PluginConfiguration>(c => c.LastRun != default)), times);
}
