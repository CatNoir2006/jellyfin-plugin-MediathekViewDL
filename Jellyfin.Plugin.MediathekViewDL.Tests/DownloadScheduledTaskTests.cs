using System.Xml.Serialization;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using Jellyfin.Plugin.MediathekViewDL.Tasks;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadScheduledTaskTests
{
    private static readonly DateTime _earlier = new(2026, 12, 1, 20, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime _now = new(2026, 12, 23, 20, 15, 0, DateTimeKind.Utc);
    private PluginConfiguration _configuration = new();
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

        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() => _configuration);
        _configurationMock.Setup(x => x.TryUpdate(It.IsAny<PluginConfiguration>())).Callback((PluginConfiguration saved) => _configuration = saved).Returns(true);
        _processorMock
            .Setup(x => x.ProcessSubscriptionAsync(It.IsAny<Subscription>(), It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
            .Callback((Subscription subscription, SubscriptionRun _, CancellationToken _) => _processed.Add(subscription.Name))
            .ReturnsAsync(0);
        _task = new DownloadScheduledTask(Mock.Of<ILogger<DownloadScheduledTask>>(), SubscriptionProcessorFactory.CreateRunner(_processorMock.Object, _configurationMock.Object), _configurationMock.Object);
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
    public async Task ExecuteAsync_ShouldOnlyRunWhatIsDownloaded()
    {
        // Arrange
        _configuration.Subscriptions[0].IsEnabled = false;
        _configuration.Subscriptions[1].IsVirtual = true;

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal(["Trailer.AT"], _processed);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldUseTheSettingsOfNow_WhenTheyChangeDuringARun()
    {
        // Arrange: while the first one runs, the user deletes the second and changes the third, which replaces the whole configuration
        var changed = new PluginConfiguration();
        changed.Subscriptions.Add(_configuration.Subscriptions[0]);
        changed.Subscriptions.Add(_configuration.Subscriptions[2] with { Name = "Trailer" });
        _processorMock
            .Setup(x => x.ProcessSubscriptionAsync(_configuration.Subscriptions[0], It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
            .Callback(() => _configuration = changed)
            .ReturnsAsync(0);

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal(["Trailer"], _processed);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldShowHowFarTheSubscriptionIs()
    {
        // Arrange
        _configuration.Subscriptions.RemoveAt(2);
        var progress = new Mock<IProgress<double>>();
        var reported = new List<double>();
        progress.Setup(x => x.Report(It.IsAny<double>())).Callback((double value) => reported.Add(value));
        _processorMock
            .Setup(x => x.ProcessSubscriptionAsync(It.IsAny<Subscription>(), It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
            .Callback((Subscription _, SubscriptionRun run, CancellationToken _) => run.Report(RunStage.Asking, 1, 2))
            .ReturnsAsync(0);

        // Act
        await _task.ExecuteAsync(progress.Object, CancellationToken.None);

        // Assert: half of the task for each of the two
        Assert.Equal([0, 0, 10, 50, 50, 60, 100, 100], reported);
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

    [Fact]
    public async Task ExecuteAsync_ShouldKeepSettingsSavedMeanwhile()
    {
        // Arrange: the user changes the user agent, renames one subscription, adds one and deletes one
        During("Tatort", () => SaveSettings(settings =>
        {
            settings.Network.UserAgent = "Neu/1";
            settings.Subscriptions[1].Name = "Umbenannt";
            settings.Subscriptions.RemoveAt(2);
            settings.Subscriptions.Add(new Subscription { Id = Guid.NewGuid(), Name = "Neu" });
        }));

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal("Neu/1", _configuration.Network.UserAgent);
        Assert.Equal(["Tatort", "Umbenannt", "Neu"], _configuration.Subscriptions.Select(subscription => subscription.Name));
        VerifyLastRunSaved(Times.Once());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSaveTheLastDownload_WhenSettingsWereSavedMeanwhile()
    {
        // Arrange: "Tatort" finds something before the user saves, "Trailer.AT" afterwards, "Zerrissen" nothing
        During("Tatort", subscription => subscription.LastDownloadedTimestamp = _now);
        During("Zerrissen", () => SaveSettings(settings =>
        {
            settings.Subscriptions[0].LastDownloadedTimestamp = null;
            settings.Subscriptions[1].LastDownloadedTimestamp = _earlier;
        }));
        During("Trailer.AT", subscription => subscription.LastDownloadedTimestamp = _now);

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal([_now, _earlier, _now], _configuration.Subscriptions.Select(subscription => subscription.LastDownloadedTimestamp));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSaveTheLastDownload_WhenAnotherSubscriptionFails()
    {
        // Arrange
        During("Tatort", subscription => subscription.LastDownloadedTimestamp = _now);
        Fail("Zerrissen", new InvalidOperationException("broken"));

        // Act
        await Assert.ThrowsAsync<AggregateException>(() => _task.ExecuteAsync(new Progress<double>(), CancellationToken.None));

        // Assert
        Assert.Equal([_now, null, null], _configuration.Subscriptions.Select(subscription => subscription.LastDownloadedTimestamp));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotRestoreTheLastDownload_WhenTheUserResetsTheHistory()
    {
        // Arrange
        During("Tatort", subscription => subscription.LastDownloadedTimestamp = _now);
        During("Zerrissen", () => _configuration.Subscriptions[0].LastDownloadedTimestamp = null);

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Null(_configuration.Subscriptions[0].LastDownloadedTimestamp);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotRestoreTheLastDownload_WhenNothingNewWasFound()
    {
        // Arrange: "Tatort" finds nothing, then the user saves the settings and resets its history
        _configuration.Subscriptions[0].LastDownloadedTimestamp = _earlier;
        During("Zerrissen", () => SaveSettings(settings => settings.Subscriptions[0].LastDownloadedTimestamp = null));

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Null(_configuration.Subscriptions[0].LastDownloadedTimestamp);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepANewerDownload_WhenASubscriptionIsAlsoStartedByHand()
    {
        // Arrange
        During("Tatort", subscription => subscription.LastDownloadedTimestamp = _earlier);
        During("Zerrissen", () => SaveSettings(settings => settings.Subscriptions[0].LastDownloadedTimestamp = _now));

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal(_now, _configuration.Subscriptions[0].LastDownloadedTimestamp);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepANewerDownload_AfterTheUserResetTheHistory()
    {
        // Arrange: reset the history, save the settings, start the subscription by hand
        During("Tatort", subscription => subscription.LastDownloadedTimestamp = _earlier);
        During("Zerrissen", () =>
        {
            _configuration.Subscriptions[0].LastDownloadedTimestamp = null;
            SaveSettings(settings => settings.Subscriptions[0].LastDownloadedTimestamp = _now);
        });

        // Act
        await _task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.Equal(_now, _configuration.Subscriptions[0].LastDownloadedTimestamp);
    }

    // Jellyfin replaces the whole configuration by what the settings page sends, all objects are new.
    private void SaveSettings(Action<PluginConfiguration> change)
    {
        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var stream = new MemoryStream();
        serializer.Serialize(stream, _configuration);
        stream.Position = 0;
        var fromSettingsPage = (PluginConfiguration)serializer.Deserialize(stream)!;
        change(fromSettingsPage);
        _configuration = fromSettingsPage;
    }

    private void During(string name, Action action) => During(name, _ => action());

    private void During(string name, Action<Subscription> action) => _processorMock
        .Setup(x => x.ProcessSubscriptionAsync(It.Is<Subscription>(subscription => subscription.Name == name), It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
        .Callback((Subscription subscription, SubscriptionRun _, CancellationToken _) => action(subscription))
        .ReturnsAsync(1);

    private void Fail(string name, Exception error, Action? before = null) => _processorMock
        .Setup(x => x.ProcessSubscriptionAsync(It.Is<Subscription>(subscription => subscription.Name == name), It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
        .Callback(() =>
        {
            _processed.Add(name);
            before?.Invoke();
        })
        .ThrowsAsync(error);

    private void VerifyLastRunSaved(Times times) => _configurationMock.Verify(x => x.TryUpdate(It.Is<PluginConfiguration>(c => c.LastRun != default)), times);
}
