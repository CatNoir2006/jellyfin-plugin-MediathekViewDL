using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class SubscriptionRunnerTests : IDisposable
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private readonly Mock<ISubscriptionProcessor> _processorMock = new();
    private readonly Mock<IConfigurationProvider> _configurationMock = new();
    private PluginConfiguration _configuration = new();
    private readonly Mock<ILogger<SubscriptionRunner>> _loggerMock = new();
    private readonly SubscriptionRunner _runner;
    private readonly List<string> _processed = [];
    private readonly Dictionary<string, Func<Subscription, SubscriptionRun, CancellationToken, Task>> _actions = [];

    public SubscriptionRunnerTests()
    {
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() => _configuration);
        _processorMock
            .Setup(x => x.ProcessSubscriptionAsync(It.IsAny<Subscription>(), It.IsAny<SubscriptionRun>(), It.IsAny<CancellationToken>()))
            .Returns(async (Subscription subscription, SubscriptionRun run, CancellationToken token) =>
            {
                _processed.Add(subscription.Name);
                if (_actions.TryGetValue(subscription.Name, out var action))
                {
                    await action(subscription, run, token);
                }

                return 0;
            });
        _runner = SubscriptionProcessorFactory.CreateRunner(_processorMock.Object, _configurationMock.Object, _loggerMock.Object);
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task RunAsync_ShouldTellHowItWent()
    {
        // Arrange
        var progress = new List<double>();
        _actions["Karambolage"] = (_, run, _) =>
        {
            run.Report(RunStage.Checking, 1, 2);
            run.Note(RunOutcome.New, CreateEntry("Das Brot"), "Das Brot.mkv");
            return Task.CompletedTask;
        };

        // Act
        var run = await _runner.RunAsync(CreateSubscription("Karambolage"), new Reporter(progress), CancellationToken.None);

        // Assert
        Assert.Equal((RunStatus.Finished, 100d, 1, "Karambolage"), (run.Status, run.Progress, run.Count(RunOutcome.New), run.SubscriptionName));
        Assert.True(run.EndedAt >= run.StartedAt);
        Assert.Equal([65], progress);
        Assert.Same(run, Assert.Single(_runner.GetRuns()));
    }

    [Fact]
    public async Task RunAsync_ShouldNotThrow_WhenTheSubscriptionFails()
    {
        // Arrange: a timeout looks like a cancellation, but nobody cancelled it
        _actions["Kaputt"] = (_, _, _) => throw new InvalidOperationException("broken");
        _actions["Zu langsam"] = (_, _, _) => throw new TaskCanceledException("timeout");

        // Act
        var broken = await _runner.RunAsync(CreateSubscription("Kaputt"), null, CancellationToken.None);
        var slow = await _runner.RunAsync(CreateSubscription("Zu langsam"), null, CancellationToken.None);
        var next = await _runner.RunAsync(CreateSubscription("Karambolage"), null, CancellationToken.None);

        // Assert
        Assert.Equal((RunStatus.Failed, "Unerwarteter Fehler, Näheres steht im Server-Log: broken"), (broken.Status, broken.ErrorMessage));
        Assert.IsType<InvalidOperationException>(broken.Error);
        Assert.Equal((RunStatus.Failed, "timeout"), (slow.Status, slow.Error?.Message));
        Assert.Equal((RunStatus.Finished, null), (next.Status, next.ErrorMessage));
    }

    [Fact]
    public async Task Start_ShouldRunOneAfterAnother()
    {
        // Arrange
        var (started, go) = Hold("Erstes");

        // Act
        var first = _runner.Start(CreateSubscription("Erstes"));
        await started.Task.WaitAsync(_patience);
        var second = _runner.Start(CreateSubscription("Zweites"));
        await Task.Delay(50);
        var (whileFirst, processed) = ((first.Status, second.Status), _processed.ToList());
        go.SetResult();
        await WaitForAsync(second);

        // Assert
        Assert.Equal((RunStatus.Running, RunStatus.Queued), whileFirst);
        Assert.Equal(["Erstes"], processed);
        Assert.Equal((RunStatus.Finished, RunStatus.Finished), (first.Status, second.Status));
        Assert.Equal(["Zweites", "Erstes"], _runner.GetRuns().Select(run => run.SubscriptionName));
    }

    [Fact]
    public async Task Start_ShouldKeepTheOrder()
    {
        // Arrange
        var names = Enumerable.Range(1, 100).Select(number => $"Abo {number}").ToList();
        var subscriptions = names.Select(CreateSubscription).ToList(); // before the first run reads the settings
        var (started, go) = Hold(names[0]);

        // Act
        var runs = subscriptions.Select(_runner.Start).ToList();
        await started.Task.WaitAsync(_patience);
        go.SetResult();
        await WaitForAsync(runs[^1]);

        // Assert: whoever starts several at once does not want the last one first
        Assert.Equal(names, _processed);
    }

    [Fact]
    public async Task Start_ShouldNotProcessARun_WhenItIsEndedRightAway()
    {
        // Arrange: it has its turn at once, but has not begun when the user ends it
        var subscription = CreateSubscription("Abo");
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() =>
        {
            _runner.Cancel(_runner.GetRuns()[0].Id);
            return _configuration;
        });

        // Act
        var cancelled = _runner.Start(subscription);
        await WaitForAsync(cancelled);
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() => _configuration);
        var next = _runner.Start(subscription);
        await WaitForAsync(next);

        // Assert
        Assert.Equal((RunStatus.Cancelled, RunStatus.Finished), (cancelled.Status, next.Status));
        Assert.Equal(["Abo"], _processed);
        Assert.Same(next, Assert.Single(_runner.GetRuns()));
    }

    [Fact]
    public async Task Start_ShouldNotRunASubscriptionTwiceAtOnce()
    {
        // Arrange
        var (started, go) = Hold("Karambolage");
        var subscription = CreateSubscription("Karambolage");

        // Act
        var first = _runner.Start(subscription);
        await started.Task.WaitAsync(_patience);
        var second = _runner.Start(subscription);
        go.SetResult();
        await WaitForAsync(first);
        _actions.Clear();
        var third = _runner.Start(subscription);
        await WaitForAsync(third);

        // Assert
        Assert.Same(first, second);
        Assert.NotSame(first, third);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancel_ShouldOnlyEndThisRun(bool isRunning)
    {
        // Arrange
        var (started, go) = Hold("Erstes");
        var first = _runner.Start(CreateSubscription("Erstes"));
        await started.Task.WaitAsync(_patience);
        var second = _runner.Start(CreateSubscription("Zweites"));
        var third = _runner.Start(CreateSubscription("Drittes"));
        var cancelled = isRunning ? first : second;

        // Act
        var isCancelled = _runner.Cancel(cancelled.Id);
        await WaitForAsync(cancelled);
        go.TrySetResult();
        await WaitForAsync(third);

        // Assert
        Assert.True(isCancelled);
        Assert.Equal((RunStatus.Cancelled, RunStatus.Finished), (cancelled.Status, third.Status));
        Assert.Equal(isRunning ? ["Erstes", "Zweites", "Drittes"] : ["Erstes", "Drittes"], _processed);
        Assert.False(_runner.Cancel(cancelled.Id));
        Assert.False(_runner.Cancel(Guid.NewGuid()));
    }

    [Fact]
    public async Task RunAsync_ShouldOnlyThrow_WhenTheCallerCancels()
    {
        // Arrange
        var (started, _) = Hold("Abo");
        var subscription = CreateSubscription("Abo");
        using var cancellation = new CancellationTokenSource();

        // Act
        var byUser = _runner.RunAsync(subscription, null, CancellationToken.None);
        await started.Task.WaitAsync(_patience);
        _runner.Cancel(_runner.GetRuns()[0].Id);
        var run = await byUser.WaitAsync(_patience);
        var byCaller = _runner.RunAsync(subscription, null, cancellation.Token);
        await cancellation.CancelAsync();

        // Assert
        Assert.Equal((RunStatus.Cancelled, null), (run.Status, run.Error));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => byCaller.WaitAsync(_patience));
        Assert.All(_runner.GetRuns(), other => Assert.Equal(RunStatus.Cancelled, other.Status));
    }

    [Fact]
    public async Task Dispose_ShouldEndAllRuns()
    {
        // Arrange
        var (started, _) = Hold("Erstes");
        var first = _runner.Start(CreateSubscription("Erstes"));
        await started.Task.WaitAsync(_patience);
        var second = _runner.Start(CreateSubscription("Zweites"));

        // Act
        _runner.Dispose();

        // Assert
        await WaitForAsync(first);
        await WaitForAsync(second);
        Assert.Equal((RunStatus.Cancelled, RunStatus.Cancelled), (first.Status, second.Status));
    }

    [Fact]
    public async Task GetRuns_ShouldForgetWhatIsOld()
    {
        // Arrange
        var number = 0;
        _actions["Karambolage"] = (_, run, _) =>
        {
            run.Note(RunOutcome.New, CreateEntry($"Neu {++number}"), string.Empty);
            run.Note(RunOutcome.Existing, CreateEntry("Alt"), string.Empty);
            return Task.CompletedTask;
        };
        var subscription = CreateSubscription("Karambolage");
        await _runner.RunAsync(CreateSubscription("Selten"), null, CancellationToken.None);

        // Act
        for (var i = 0; i < SubscriptionRunner.MaxRunsPerSubscription + 2; i++)
        {
            await _runner.RunAsync(subscription, null, CancellationToken.None);
        }

        // Assert: the last run has everything, the others only what is new. The numbers are always right
        var runs = _runner.GetRuns();
        Assert.Equal("Selten", runs[^1].SubscriptionName);
        Assert.Equal(["Neu 7, Alt", "Neu 6", "Neu 5", "Neu 4", "Neu 3"], runs.SkipLast(1).Select(run => string.Join(", ", run.GetLog().Select(entry => entry.Title))));
        Assert.All(runs.SkipLast(1), run => Assert.Equal((1, 1), (run.Count(RunOutcome.New), run.Count(RunOutcome.Existing))));
    }

    [Fact]
    public async Task GetRuns_ShouldKeepTheLastCompleteLog_WhenTheUserEndsTheNextRun()
    {
        // Arrange
        _actions["Abo"] = (_, run, _) =>
        {
            run.Note(RunOutcome.Existing, CreateEntry("Alt"), string.Empty);
            return Task.CompletedTask;
        };
        var subscription = CreateSubscription("Abo");
        await _runner.RunAsync(subscription, null, CancellationToken.None);
        var (started, _) = Hold("Abo");

        // Act
        var next = _runner.Start(subscription);
        await started.Task.WaitAsync(_patience);
        _runner.Cancel(next.Id);
        await WaitForAsync(next);
        await Task.Delay(50);

        // Assert
        Assert.Equal("Alt", Assert.Single(_runner.GetRuns()[1].GetLog()).Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_ShouldSaveTheLastDownload_IntoTheConfigurationOfNow(bool findsSomething)
    {
        // Arrange: the settings are saved during the run, all objects are new
        var time = new DateTime(2026, 12, 25, 20, 15, 0, DateTimeKind.Utc);
        var subscription = CreateSubscription("Abo");
        _actions["Abo"] = (known, run, _) =>
        {
            SaveSettings(new Subscription { Id = subscription.Id, Name = "Umbenannt" });
            if (findsSomething)
            {
                known.LastDownloadedTimestamp = time;
                run.Note(RunOutcome.New, CreateEntry("Neu"), string.Empty);
            }

            return Task.CompletedTask;
        };
        var saved = new TaskCompletionSource();
        _configurationMock.Setup(x => x.TryUpdate(It.IsAny<PluginConfiguration>())).Callback((PluginConfiguration configuration) => saved.TrySetResult()).Returns(true);

        // Act
        await WaitForAsync(_runner.Start(subscription));
        await Task.WhenAny(saved.Task, Task.Delay(findsSomething ? _patience : TimeSpan.FromMilliseconds(100)));

        // Assert
        Assert.Equal((findsSomething, "Umbenannt", findsSomething ? time : null), (saved.Task.IsCompleted, _configuration.Subscriptions[0].Name, _configuration.Subscriptions[0].LastDownloadedTimestamp));
    }

    [Fact]
    public async Task Start_ShouldEndTheRun_WhenTheSubscriptionCannotBeRead()
    {
        // Arrange
        var subscription = CreateSubscription("Abo");
        _configurationMock.Setup(x => x.ConfigurationOrNull).Throws(new InvalidOperationException("Collection was modified"));

        // Act
        var broken = _runner.Start(subscription);
        await WaitForAsync(broken);
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() => _configuration);
        var next = _runner.Start(subscription);
        await WaitForAsync(next);

        // Assert: otherwise it would wait for ever, and everybody else with it
        Assert.Equal((RunStatus.Failed, RunStatus.Finished), (broken.Status, next.Status));
    }

    [Fact]
    public async Task RunAsync_ShouldRunItself_WhenTheOneItWaitedForWasLeftAlone()
    {
        // Arrange: a browser waits for the run
        var (started, go) = Hold("Abo");
        var subscription = CreateSubscription("Abo");
        using var browser = new CancellationTokenSource();
        var byBrowser = _runner.RunAsync(subscription, null, browser.Token);
        await started.Task.WaitAsync(_patience);
        var byTask = _runner.RunAsync(subscription, null, CancellationToken.None);

        // Act: it is closed
        await browser.CancelAsync();
        go.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => byBrowser.WaitAsync(_patience));
        var run = await byTask.WaitAsync(_patience);

        // Assert: the subscription would otherwise wait for the next run of the task
        Assert.Equal(RunStatus.Finished, run.Status);
        Assert.Equal(["Abo", "Abo"], _processed);
    }

    [Fact]
    public async Task RunAsync_ShouldGoOn_WhenTheUserEndsTheRunItWaitsFor()
    {
        // Arrange
        var (started, _) = Hold("Abo");
        var subscription = CreateSubscription("Abo");
        var byUser = _runner.Start(subscription);
        await started.Task.WaitAsync(_patience);
        var byTask = _runner.RunAsync(subscription, null, CancellationToken.None);

        // Act
        _runner.Cancel(byUser.Id);

        // Assert
        Assert.Same(byUser, await byTask.WaitAsync(_patience));
        Assert.Equal(["Abo"], _processed);
    }

    [Fact]
    public async Task Start_ShouldGoOn_WhenTheTimeCannotBeSaved()
    {
        // Arrange
        _actions["Abo"] = (_, run, _) =>
        {
            run.Note(RunOutcome.New, CreateEntry("Neu"), string.Empty);
            return Task.CompletedTask;
        };
        _configurationMock.Setup(x => x.TryUpdate(It.IsAny<PluginConfiguration>())).Throws(new IOException("disk full"));
        var subscription = CreateSubscription("Abo");

        // Act
        var first = _runner.Start(subscription);
        await WaitForAsync(first);
        var second = _runner.Start(subscription);
        await WaitForAsync(second);

        // Assert
        Assert.Equal((RunStatus.Finished, RunStatus.Finished), (first.Status, second.Status));
        await WaitUntilAsync(() => _loggerMock.Invocations.Count(call => call.Arguments[0] is LogLevel.Error) == 2);
    }

    [Fact]
    public async Task Start_ShouldUseTheSettings_FromWhenItIsItsTurn()
    {
        // Arrange
        var (started, go) = Hold("Erstes");
        var (first, second, third) = (CreateSubscription("Erstes"), CreateSubscription("Falsch"), CreateSubscription("Gelöscht"));
        _runner.Start(first);
        await started.Task.WaitAsync(_patience);
        var corrected = _runner.Start(second);
        var deleted = _runner.Start(third);

        // Act: the user corrects the second one and deletes the third one while they wait
        SaveSettings(first, new Subscription { Id = second.Id, Name = "Richtig" });
        go.SetResult();
        await WaitForAsync(corrected);
        await WaitForAsync(deleted);

        // Assert
        Assert.Equal(["Erstes", "Richtig"], _processed);
        Assert.Equal((RunStatus.Finished, RunStatus.Cancelled), (corrected.Status, deleted.Status));
        await WaitUntilAsync(() => _runner.GetRuns().Count == 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_ShouldWaitForTheRun_TheUserAlreadyStarted(bool callerCancels)
    {
        // Arrange
        var (started, go) = Hold("Abo");
        var subscription = CreateSubscription("Abo");
        var byUser = _runner.Start(subscription);
        await started.Task.WaitAsync(_patience);
        using var cancellation = new CancellationTokenSource();

        // Act: the scheduled task gets to the same subscription
        var byTask = _runner.RunAsync(subscription, null, cancellation.Token);
        if (callerCancels)
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => byTask.WaitAsync(_patience));
        }

        var whileRunning = (_runner.GetRuns().Count, byUser.Status);
        go.SetResult();
        await WaitForAsync(byUser);

        // Assert: a second one would hide the first one, and there is nothing left for it to find
        Assert.Equal((1, RunStatus.Running), whileRunning);
        Assert.Equal(RunStatus.Finished, byUser.Status);
        Assert.True(callerCancels || byUser == await byTask.WaitAsync(_patience));
        Assert.Equal(["Abo"], _processed);
    }

    [Fact]
    public async Task GetRuns_ShouldNotKeepRuns_ThatNeverHadTheirTurn()
    {
        // Arrange
        var (started, go) = Hold("Erstes");
        var first = _runner.Start(CreateSubscription("Erstes"));
        await started.Task.WaitAsync(_patience);
        var waiting = CreateSubscription("Zweites");

        // Act
        for (var i = 0; i < 20; i++)
        {
            var run = _runner.Start(waiting);
            _runner.Cancel(run.Id);
            await WaitForAsync(run);
        }

        go.SetResult();
        await WaitForAsync(first);

        // Assert
        await WaitUntilAsync(() => _runner.GetRuns().Count == 1);
        Assert.Same(first, _runner.GetRuns()[0]);
    }

    [Fact]
    public async Task RunAsync_ShouldEndAtOnce_WhenTheServerShutsDown()
    {
        // Arrange
        _runner.Dispose();

        // Act: the scheduled task goes on until it is told to stop
        var run = await _runner.RunAsync(CreateSubscription("Abo"), null, CancellationToken.None).WaitAsync(_patience);

        // Assert
        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.Empty(_processed);
    }

    [Theory]
    [InlineData(RunStatus.Finished)]
    [InlineData(RunStatus.Cancelled)]
    public void End_ShouldKeepTheWarning(RunStatus status)
    {
        // Arrange
        var run = new SubscriptionRun(Guid.NewGuid(), "Abo");
        run.Start();

        // Act: the first one tells the most
        run.Warn("Die Suche ist fehlgeschlagen");
        run.Warn("Noch etwas");
        run.End(status);

        // Assert
        Assert.Equal("Die Suche ist fehlgeschlagen", run.ErrorMessage);
    }

    [Theory]
    [InlineData(RunOutcome.Failed, RunOutcome.New, RunOutcome.Failed)] // one language is missing
    [InlineData(RunOutcome.New, RunOutcome.Waiting, RunOutcome.Existing, RunOutcome.New)]
    [InlineData(RunOutcome.Waiting, RunOutcome.Existing, RunOutcome.Waiting)]
    [InlineData(RunOutcome.Existing, RunOutcome.Skipped, RunOutcome.Existing)] // the other languages are not wanted
    public void Count_ShouldOnlyKnowTheMostImportantDecision_OfAnEpisode(RunOutcome expected, params RunOutcome[] outcomes)
    {
        // Arrange
        var run = new SubscriptionRun(Guid.NewGuid(), "Karambolage");
        var entries = outcomes.Select((outcome, i) => (Outcome: outcome, Entry: CreateEntry($"Fassung {i}"))).ToList();

        // Act
        run.AddEpisode("Das Brot", entries.Select(entry => entry.Entry));
        entries.ForEach(entry => run.Note(entry.Outcome, entry.Entry, string.Empty));
        run.AddEpisode("Das Rad", [CreateEntry("Das Rad")]);

        // Assert: the other episode has no decision yet
        Assert.Equal((2, 1), (run.Total, run.Count(expected)));
        Assert.Equal(1, Enum.GetValues<RunOutcome>().Sum(run.Count));
        Assert.Equal((outcomes.Length, outcomes.Contains(RunOutcome.New)), (run.GetLog().Count(entry => entry.Episode == "Das Brot"), run.HasNews));
    }

    [Fact]
    public void Log_ShouldShowReplacedEntries_WithTheDecisionAboutTheirEpisode()
    {
        // Arrange
        var run = new SubscriptionRun(Guid.NewGuid(), "Karambolage");
        var (old, other, current) = (CreateEntry("Alt"), CreateEntry("Noch nicht entschieden"), CreateEntry("Neu"));
        run.AddEpisode("1", [old, current]);
        run.Note(RunOutcome.Skipped, old, RunTexts.ReplacedByArte, counts: false);
        run.Note(RunOutcome.Skipped, other, RunTexts.ReplacedByArte, counts: false);
        var before = (run.GetLog().Count, run.Count(RunOutcome.Skipped));

        // Act
        run.Note(RunOutcome.New, current, string.Empty);

        // Assert: until then the episode would look as if the subscription did not want it
        Assert.Equal((0, 0), before);
        Assert.Equal(["Neu", "Alt"], run.GetLog().Select(entry => entry.Title));
        Assert.Equal((1, 0), (run.Count(RunOutcome.New), run.Count(RunOutcome.Skipped)));
    }

    [Fact]
    public void Note_ShouldNotFillTheMemory_WhenASearchFindsTooMuch()
    {
        // Arrange
        var run = new SubscriptionRun(Guid.NewGuid(), "Alles");

        // Act
        for (var i = 0; i < SubscriptionRun.MaxUnimportantEntries + 10; i++)
        {
            run.Note(i % 2 == 0 ? RunOutcome.Existing : RunOutcome.Skipped, CreateEntry($"Alt {i}"), string.Empty);
        }

        run.Note(RunOutcome.New, CreateEntry("Neu"), string.Empty);
        run.Note(RunOutcome.Failed, CreateEntry("Kaputt"), string.Empty);

        // Assert
        Assert.Equal(SubscriptionRun.MaxUnimportantEntries + 2, run.GetLog().Count);
        Assert.Equal((2505, 2505, 1, 1), (run.Count(RunOutcome.Existing), run.Count(RunOutcome.Skipped), run.Count(RunOutcome.New), run.Count(RunOutcome.Failed)));
        Assert.Equal(["Neu", "Kaputt"], run.GetLog().TakeLast(2).Select(entry => entry.Title));
    }

    [Theory]
    [InlineData(RunStage.Searching, 1, 2, 5)]
    [InlineData(RunStage.Searching, 5, 2, 10)] // there can be less than the search said
    [InlineData(RunStage.Asking, 0, 1, 10)]
    [InlineData(RunStage.Asking, 1, 1, 30)]
    [InlineData(RunStage.Checking, 0, 0, 100)] // nothing to check
    [InlineData(RunStage.Checking, 1, 2, 65)]
    public void Report_ShouldAlwaysGoForward(RunStage stage, int done, int total, double expected)
    {
        // Arrange
        var run = new SubscriptionRun(Guid.NewGuid(), "Abo");

        // Act
        run.Report(stage, done, total);

        // Assert
        Assert.Equal((stage, expected), (run.Stage, run.Progress));
    }

    private Subscription CreateSubscription(string name)
    {
        var subscription = new Subscription { Id = Guid.NewGuid(), Name = name };
        _configuration.Subscriptions.Add(subscription);
        return subscription;
    }

    private static ResultItemDto CreateEntry(string title) => new() { Id = title, Channel = "ARTE.DE", Topic = "Karambolage", Title = title, Description = string.Empty, VideoUrls = [], SubtitleUrls = [], ExternalIds = [] };

    private static Task WaitForAsync(SubscriptionRun run) => WaitUntilAsync(() => !run.IsActive);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var patience = new CancellationTokenSource(_patience);
        while (!condition())
        {
            await Task.Delay(5, patience.Token);
        }
    }

    private void SaveSettings(params Subscription[] subscriptions)
    {
        var saved = new PluginConfiguration();
        foreach (var subscription in subscriptions)
        {
            saved.Subscriptions.Add(subscription);
        }

        _configuration = saved;
    }

    // Lets a run wait until the test goes on.
    private (TaskCompletionSource Started, TaskCompletionSource Go) Hold(string name)
    {
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        _actions[name] = async (_, _, token) =>
        {
            started.TrySetResult();
            await go.Task.WaitAsync(token);
        };
        return (started, go);
    }

    private sealed class Reporter(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
