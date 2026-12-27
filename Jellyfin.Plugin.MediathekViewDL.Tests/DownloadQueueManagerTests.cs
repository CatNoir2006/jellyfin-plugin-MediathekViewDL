using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Finishing;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadQueueManagerTests : IDisposable
{
    private readonly Mock<IConfigurationProvider> _configurationProviderMock = new();
    private readonly Mock<IDownloadManager> _downloadManagerMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyRepositoryMock = new();
    private readonly Mock<ILibraryManager> _libraryManagerMock = new();
    private readonly PluginConfiguration _configuration = new();
    private DownloadQueueManager? _manager;

    public void Dispose()
    {
        _manager?.Dispose();
    }

    private DownloadQueueManager CreateManager(int maxParallelDownloads, bool scanLibraryAfterDownload = true)
    {
        _configuration.Download = new DownloadOptions
        {
            MaxParallelDownloads = maxParallelDownloads,
            ScanLibraryAfterDownload = scanLibraryAfterDownload
        };

        _configurationProviderMock.SetupGet(p => p.ConfigurationOrNull).Returns(_configuration);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(s => s.GetService(typeof(IDownloadManager))).Returns(_downloadManagerMock.Object);
        var finisher = new DownloadFinisher(
            Mock.Of<INfoService>(),
            _historyRepositoryMock.Object,
            _libraryManagerMock.Object,
            _configurationProviderMock.Object,
            Mock.Of<ILogger<DownloadFinisher>>());
        serviceProviderMock.Setup(s => s.GetService(typeof(IDownloadFinisher))).Returns(finisher);

        var serviceScopeMock = new Mock<IServiceScope>();
        serviceScopeMock.SetupGet(s => s.ServiceProvider).Returns(serviceProviderMock.Object);

        var serviceScopeFactoryMock = new Mock<IServiceScopeFactory>();
        serviceScopeFactoryMock.Setup(f => f.CreateScope()).Returns(serviceScopeMock.Object);

        _manager = new DownloadQueueManager(
            serviceScopeFactoryMock.Object,
            new Mock<ILogger<DownloadQueueManager>>().Object,
            _configurationProviderMock.Object);

        return _manager;
    }

    /// <summary>
    /// Sets the download manager mock up so that jobs titled "A" and "B" run until they are
    /// released via <see cref="BlockingJobsHelper.FinishA"/> / <see cref="BlockingJobsHelper.FinishB"/>.
    /// Tracks current and maximum observed concurrency.
    /// </summary>
    private BlockingJobsHelper SetupBlockingJobs()
    {
        var jobs = new BlockingJobsHelper();

        _downloadManagerMock.Setup(m => m.ExecuteJobAsync(
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .Returns((DownloadJob job, IProgress<double> progress, CancellationToken ct) =>
            {
                var isJobA = job.Title == "A";
                var started = isJobA ? jobs.StartedA : jobs.StartedB;
                var finish = isJobA ? jobs.FinishA : jobs.FinishB;

                var newCount = Interlocked.Increment(ref jobs.CurrentCount);
                var observedMax = Volatile.Read(ref jobs.MaxCount);
                while (newCount > observedMax && Interlocked.CompareExchange(ref jobs.MaxCount, newCount, observedMax) != observedMax)
                {
                    observedMax = Volatile.Read(ref jobs.MaxCount);
                }

                started.SetResult();

                return finish.Task.ContinueWith(
                    _ =>
                    {
                        Interlocked.Decrement(ref jobs.CurrentCount);
                        ct.ThrowIfCancellationRequested();
                        return CreateResult(isJobA ? !jobs.FailA : !jobs.FailB);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });

        return jobs;
    }

    private sealed class BlockingJobsHelper
    {
        public TaskCompletionSource StartedA { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StartedB { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishA { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishB { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailA { get; set; }
        public bool FailB { get; set; }
        public int CurrentCount;
        public int MaxCount;
    }

    private static DownloadJobResult CreateResult(bool success) => new() { Success = success, ItemResults = [new DownloadItemResult { Success = success }] };

    private static DownloadJob CreateJob(string title, string itemId = "test-item")
    {
        return new DownloadJob
        {
            ItemId = itemId,
            ItemInfo = new VideoInfo { Title = title },
            Title = title
        };
    }

    private static async Task WaitForConditionAsync(Func<bool> condition, TimeSpan timeout, string description)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < timeout)
        {
            await Task.Delay(10);
        }

        if (!condition())
        {
            throw new TimeoutException($"Condition was not met within {timeout.TotalSeconds}s: {description}.");
        }
    }

    [Fact]
    public async Task QueueJob_ShouldRunDownloadsInParallel_WhenMaxParallelDownloadsIsGreaterThanOne()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 2);
        var jobs = SetupBlockingJobs();

        manager.QueueJob(CreateJob("A"));
        manager.QueueJob(CreateJob("B"));

        var activeDownloads = manager.GetActiveDownloads().ToDictionary(d => d.Job.Title);

        // Act — wait until both jobs are running at the same time.
        await Task.WhenAll(jobs.StartedA.Task, jobs.StartedB.Task).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert — due to limit 2 both jobs run concurrently and neither has finished yet.
        Assert.Equal(2, Volatile.Read(ref jobs.CurrentCount));
        Assert.Equal(DownloadStatus.Downloading, activeDownloads["A"].Status);
        Assert.Equal(DownloadStatus.Downloading, activeDownloads["B"].Status);

        // Act — release both jobs and wait until they finished.
        jobs.FinishA.SetResult();
        jobs.FinishB.SetResult();

        await WaitForConditionAsync(
            () => activeDownloads.Values.All(d => d.Status == DownloadStatus.Finished),
            TimeSpan.FromSeconds(10),
            "both downloads finished");

        // Assert
        Assert.Equal(2, Volatile.Read(ref jobs.MaxCount));
    }

    [Fact]
    public async Task QueueJob_ShouldRunDownloadsSequentially_WhenConfiguredValueIsClampedToOne()
    {
        // Arrange — value 0 is outside the supported range and must be clamped to 1.
        var manager = CreateManager(maxParallelDownloads: 0);
        var jobs = SetupBlockingJobs();

        manager.QueueJob(CreateJob("A"));
        manager.QueueJob(CreateJob("B"));

        var activeDownloads = manager.GetActiveDownloads().ToDictionary(d => d.Job.Title);

        // Act — wait until the first job is running.
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForConditionAsync(
            () => activeDownloads["A"].Status == DownloadStatus.Downloading,
            TimeSpan.FromSeconds(10),
            "download A started");

        // Assert — download B stays queued while download A is running.
        Assert.Equal(1, Volatile.Read(ref jobs.CurrentCount));
        await Task.Delay(200);
        Assert.False(jobs.StartedB.Task.IsCompleted);
        Assert.Equal(1, Volatile.Read(ref jobs.CurrentCount));

        // Act — finish download A so download B can start.
        jobs.FinishA.SetResult();
        await jobs.StartedB.Task.WaitAsync(TimeSpan.FromSeconds(10));
        jobs.FinishB.SetResult();

        await WaitForConditionAsync(
            () => activeDownloads.Values.All(d => d.Status == DownloadStatus.Finished),
            TimeSpan.FromSeconds(10),
            "both downloads finished");

        // Assert — no more than one download ever ran at the same time.
        Assert.Equal(1, Volatile.Read(ref jobs.MaxCount));
    }

    [Fact]
    public async Task ExecuteDownloadAsync_ScanLibraryAfterDownload_ShouldTriggerScanAfterLastRunningDownload()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 2);
        var jobs = SetupBlockingJobs();

        manager.QueueJob(CreateJob("A"));
        manager.QueueJob(CreateJob("B"));

        var activeDownloads = manager.GetActiveDownloads().ToDictionary(d => d.Job.Title);

        await Task.WhenAll(jobs.StartedA.Task, jobs.StartedB.Task).WaitAsync(TimeSpan.FromSeconds(10));

        // Act — finish only download A while download B is still running.
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(
            () => activeDownloads["A"].Status == DownloadStatus.Finished,
            TimeSpan.FromSeconds(10),
            "download A finished");

        // Assert — the scan must not be triggered while another download is still running.
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Never);

        // Act — finish download B so the queue is drained.
        jobs.FinishB.SetResult();
        await WaitForConditionAsync(
            () => activeDownloads["B"].Status == DownloadStatus.Finished,
            TimeSpan.FromSeconds(10),
            "download B finished");

        // The scan follows a moment after the status, so wait for the scan itself.
        await WaitForConditionAsync(
            () => _libraryManagerMock.Invocations.Any(i => i.Method.Name == nameof(ILibraryManager.QueueLibraryScan)),
            TimeSpan.FromSeconds(10),
            "library scan queued");

        // Assert — the scan is triggered exactly once, after all running downloads finished.
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Once);
    }

    [Fact]
    public async Task ExecuteDownloadAsync_ScanLibraryAfterDownload_ShouldWaitForADownloadThatIsStillFinishing()
    {
        // Arrange - download A is still writing its history when download B ends.
        var manager = CreateManager(maxParallelDownloads: 2);
        var jobs = SetupBlockingJobs();
        var historyOfAWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _historyRepositoryMock
            .Setup(r => r.AddAsync(It.Is<HistoryEpisode>(episode => episode.Title == "A")))
            .Returns(historyOfAWritten.Task);
        _historyRepositoryMock
            .Setup(r => r.AddAsync(It.Is<HistoryEpisode>(episode => episode.Title == "B")))
            .Returns(Task.CompletedTask);

        var jobA = CreateJob("A");
        jobA.DownloadItems.Add(new DownloadItem { SourceUrl = "https://example.org/a.mp4", DestinationPath = "A.mkv" });
        var jobB = CreateJob("B");
        jobB.DownloadItems.Add(new DownloadItem { SourceUrl = "https://example.org/b.mp4", DestinationPath = "B.mkv" });
        manager.QueueJob(jobA);
        manager.QueueJob(jobB);
        await Task.WhenAll(jobs.StartedA.Task, jobs.StartedB.Task).WaitAsync(TimeSpan.FromSeconds(10));

        // Act - A waits on its history, B ends meanwhile
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(
            () => _historyRepositoryMock.Invocations.Any(i => i.Method.Name == nameof(IDownloadHistoryRepository.AddAsync)),
            TimeSpan.FromSeconds(10),
            "A writes its history");
        jobs.FinishB.SetResult();
        var downloads = manager.GetActiveDownloads().ToDictionary(download => download.Job.Title);
        await WaitForConditionAsync(() => downloads["B"].Status == DownloadStatus.Finished, TimeSpan.FromSeconds(10), "B finished");
        await Task.Delay(200);

        // Assert
        Assert.NotEqual(DownloadStatus.Finished, downloads["A"].Status);
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Never);

        // Act - A goes on
        historyOfAWritten.SetResult();
        await WaitForConditionAsync(() => downloads["A"].Status == DownloadStatus.Finished, TimeSpan.FromSeconds(10), "A finished");
        await Task.Delay(200);

        // Assert
        Assert.Equal(100, downloads["A"].Progress);
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Once);
    }

    public static TheoryData<string, DownloadItemResult[], int> PartialResults => new()
    {
        { "video saved, subtitle failed", [new() { Success = true }, new() { Success = false }], 1 },
        { "video there since the last run, subtitle failed", [new() { Success = true, Skipped = true }, new() { Success = false }], 0 },
        { "all failed", [new() { Success = false }, new() { Success = false }], 0 },
        { "nothing reported", [], 0 },
        { "all there already", [new() { Success = true, Skipped = true }], 0 },
        { "subtitle added to the video", [new() { Success = true, Skipped = true }, new() { Success = true }], 1 },
    };

    [Theory]
    [MemberData(nameof(PartialResults))]
    public async Task ExecuteDownloadAsync_ShouldScan_IfAnyFileIsNew(string label, DownloadItemResult[] results, int expectedScans)
    {
        // Arrange: one failed file makes the whole job fail
        var isSuccess = results.All(result => result.Success);
        var manager = CreateManager(maxParallelDownloads: 1);
        _downloadManagerMock
            .Setup(m => m.ExecuteJobAsync(It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DownloadJobResult { Success = isSuccess && results.Length > 0, ItemResults = results });

        // Act
        manager.QueueJob(CreateJob("A"));
        var download = Assert.Single(manager.GetActiveDownloads());
        await WaitForConditionAsync(() => download.Status is DownloadStatus.Finished or DownloadStatus.Failed, TimeSpan.FromSeconds(10), "download ended");
        await Task.Delay(200);

        // Assert
        Assert.True(expectedScans == _libraryManagerMock.Invocations.Count, label);
    }

    [Theory]
    [InlineData("database is locked", "database is locked")]
    [InlineData(null, "Download fehlgeschlagen (Details siehe unten).")]
    public async Task ExecuteDownloadAsync_ShouldShowWhatWentWrong(string? errorOfTheJob, string expectedMessage)
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var result = new DownloadJobResult { ErrorMessage = errorOfTheJob, ItemResults = [new() { DestinationPath = "A.mkv", ErrorMessage = "gone" }] };
        _downloadManagerMock
            .Setup(m => m.ExecuteJobAsync(It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

        // Act
        manager.QueueJob(CreateJob("A"));
        var download = Assert.Single(manager.GetActiveDownloads());
        await WaitForConditionAsync(() => download.Status == DownloadStatus.Failed, TimeSpan.FromSeconds(10), "download failed");
        await Task.Delay(50);

        // Assert
        Assert.Equal(expectedMessage, download.ErrorMessage);
        Assert.Same(result.ItemResults, download.ItemResults);
    }

    [Theory]
    [InlineData("finished", DownloadStatus.Finished)]
    [InlineData("failed", DownloadStatus.Failed)]
    [InlineData("cancelled", DownloadStatus.Cancelled)]
    [InlineData("cancelled and failed", DownloadStatus.Cancelled)] // ffmpeg stops and reports a failure
    [InlineData("cancelled, but finished", DownloadStatus.Finished)] // too late, everything is there
    public async Task ExecuteDownloadAsync_ShouldKeepTheFinalStatus_WhenAProgressReportComesLate(string end, DownloadStatus expectedStatus)
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        IProgress<double>? progress = null;
        var finish = new TaskCompletionSource<DownloadJobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloadManagerMock
            .Setup(m => m.ExecuteJobAsync(It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Callback((DownloadJob _, IProgress<double> p, CancellationToken _) => progress = p)
            .Returns(finish.Task);
        manager.QueueJob(CreateJob("A"));
        var download = Assert.Single(manager.GetActiveDownloads());
        await WaitForConditionAsync(() => progress is not null, TimeSpan.FromSeconds(10), "download started");

        // Act
        if (end.StartsWith("cancelled", StringComparison.Ordinal))
        {
            manager.CancelJob(download.Id);
        }

        if (end == "cancelled")
        {
            finish.SetCanceled();
        }
        else
        {
            finish.SetResult(CreateResult(end.EndsWith("finished", StringComparison.Ordinal)));
        }

        await WaitForConditionAsync(() => download.Status == expectedStatus, TimeSpan.FromSeconds(10), "download ended");
        await Task.Delay(100);
        progress!.Report(95);
        await Task.Delay(100);

        // Assert
        Assert.Equal(expectedStatus, download.Status);
    }

    [Fact]
    public async Task ExecuteDownloadAsync_ShouldNotScan_WhenTheSettingIsOff()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1, scanLibraryAfterDownload: false);
        var jobs = SetupBlockingJobs();
        manager.QueueJob(CreateJob("A"));
        var download = Assert.Single(manager.GetActiveDownloads());

        // Act
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(() => download.Status == DownloadStatus.Finished, TimeSpan.FromSeconds(10), "download finished");
        await Task.Delay(200);

        // Assert
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Never);
    }

    [Theory]
    [InlineData(false, "failed", 1)]
    [InlineData(false, "cancelled", 1)]
    [InlineData(true, "failed", 0)] // no new file
    public async Task ExecuteDownloadAsync_ScanLibraryAfterDownload_ShouldScan_WhenTheLastDownloadDoesNotSucceed(bool firstFails, string end, int expectedScans)
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 2);
        var jobs = SetupBlockingJobs();
        jobs.FailA = firstFails;
        jobs.FailB = true;
        manager.QueueJob(CreateJob("A"));
        manager.QueueJob(CreateJob("B"));
        var downloads = manager.GetActiveDownloads().ToDictionary(d => d.Job.Title);
        await Task.WhenAll(jobs.StartedA.Task, jobs.StartedB.Task).WaitAsync(TimeSpan.FromSeconds(10));

        // Act - A ends while B is still running, then B ends without a file
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(() => downloads["A"].Status is DownloadStatus.Finished or DownloadStatus.Failed, TimeSpan.FromSeconds(10), "download A ended");
        await Task.Delay(100);
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Never);
        if (end == "cancelled")
        {
            manager.CancelJob(downloads["B"].Id);
        }

        jobs.FinishB.SetResult();
        await WaitForConditionAsync(() => downloads["B"].Status is DownloadStatus.Failed or DownloadStatus.Cancelled, TimeSpan.FromSeconds(10), "download B ended");

        // Assert
        if (expectedScans > 0)
        {
            await WaitForConditionAsync(() => _libraryManagerMock.Invocations.Count > 0, TimeSpan.FromSeconds(5), "library scan queued");
        }

        await Task.Delay(100);
        _libraryManagerMock.Verify(l => l.QueueLibraryScan(), Times.Exactly(expectedScans));
    }

    [Fact]
    public async Task QueueJob_ShouldApplyRaisedLimitDynamically_WithoutRestart()
    {
        // Arrange — the manager is created while the configuration limit is still 1.
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();

        manager.QueueJob(CreateJob("A"));
        var activeDownloads = manager.GetActiveDownloads().ToDictionary(d => d.Job.Title);

        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadStatus.Downloading, activeDownloads["A"].Status);

        // Act — queue a second job while download A is still running.
        manager.QueueJob(CreateJob("B"));

        // The queued job waits for a free slot.

        // Act — simulate saving a raised configuration (like the settings UI would):
        // change the configuration and notify the subscribers.
        _configuration.Download = new DownloadOptions { MaxParallelDownloads = 2 };
        Plugin.RaiseConfigurationSaved();

        // Assert — download B starts while A is still running, without a restart.
        await jobs.StartedB.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, Volatile.Read(ref jobs.CurrentCount));
    }

    [Theory]
    [InlineData("fra", "/filme/Die Otter.mkv", QueueResult.NameTaken)] // the main video has no language in its name: it would count as downloaded
    [InlineData("deu", "/filme/Die Otter.mkv", QueueResult.QueuedAsFallback)] // the same version once more
    [InlineData("fra", "/filme/Die Otter.fra.mkv", QueueResult.Queued)]
    public async Task QueueJob_ShouldLetAnotherLanguageWait_WhenItHasTheSameFileName(string language, string path, QueueResult expected)
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        DownloadJob Create(string id, string lang, string video) => new()
        {
            ItemId = id,
            Title = "A",
            ItemInfo = new VideoInfo { Title = "A", Language = lang },
            DownloadItems =
            {
                new DownloadItem { SourceUrl = "https://arte.tv/a.m3u8", DestinationPath = video, JobType = DownloadType.FFmpegDownload },
                new DownloadItem { SourceUrl = "https://arte.tv/a.vtt", DestinationPath = "/filme/Die Otter.deu.vtt", JobType = DownloadType.SubtitleDownload },
            },
        };
        manager.QueueJob(Create("1", "deu", "/filme/Die Otter.mkv"));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        var result = manager.QueueJob(Create("2", language, path));

        // Assert
        Assert.Equal((expected == QueueResult.NameTaken ? 1 : 2, expected), (manager.GetActiveDownloads().Count(), result));
        jobs.FinishA.SetResult();
    }

    [Fact]
    public async Task QueueJob_ShouldNotQueueTheSameJobTwice_WhileItIsStillPending()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        manager.QueueJob(CreateJobWithFile("A", "/media/Show/S01E01.mkv"));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act - the same subscription runs again while the job is running and finds the item again.
        var result = manager.QueueJob(CreateJobWithFile("A", "/media/Show/S01E01.mkv"));

        // Assert
        Assert.Equal(QueueResult.AlreadyQueued, result);
        Assert.Single(manager.GetActiveDownloads());

        jobs.FinishA.SetResult();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueueJob_ShouldLetASecondEntryOfTheSameFileWait_UntilTheFirstOneHasEnded(bool isCancelled)
    {
        // Arrange: an episode that is listed twice, and there is room for two downloads
        var manager = CreateManager(maxParallelDownloads: 2);
        var jobs = SetupBlockingJobs();
        jobs.FailA = true;
        const string Video = "/media/Show/S01E01.mkv";
        manager.QueueJob(CreateJobWithFile("A", Video));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = CreateJobWithFile("B", Video, "other-item");

        // Act
        var result = manager.QueueJob(second);
        await Task.Delay(100);
        var startedTooEarly = jobs.StartedB.Task.IsCompleted;
        if (isCancelled)
        {
            manager.CancelJob(manager.GetActiveDownloads().Single(download => download.Job == second).Id);
        }

        jobs.FinishA.SetResult();
        jobs.FinishB.SetResult();
        await WaitForConditionAsync(() => manager.GetActiveDownloads().All(d => d.Status is DownloadStatus.Finished or DownloadStatus.Failed or DownloadStatus.Cancelled), TimeSpan.FromSeconds(10), "both ended");

        // Assert
        Assert.Equal(QueueResult.QueuedAsFallback, result);
        Assert.False(startedTooEarly);
        Assert.Equal(isCancelled ? DownloadStatus.Cancelled : DownloadStatus.Finished, manager.GetActiveDownloads().Single(download => download.Job == second).Status);
    }

    [Fact]
    public async Task QueueJob_ShouldStillStartTheThirdEntry_WhenTheSecondOneIsCancelledAndCleared()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        jobs.FailA = true;
        const string Video = "/media/Show/S01E01.mkv";
        manager.QueueJob(CreateJobWithFile("A", Video));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = CreateJobWithFile("second", Video, "second");
        manager.QueueJob(second);
        manager.QueueJob(CreateJobWithFile("B", Video, "third"));

        // Act
        manager.CancelJob(manager.GetActiveDownloads().Single(download => download.Job == second).Id);
        manager.ClearInactiveJobs();
        jobs.FinishA.SetResult();

        // Assert
        await jobs.StartedB.Task.WaitAsync(TimeSpan.FromSeconds(10));
        jobs.FinishB.SetResult();
    }

    [Fact]
    public async Task Dispose_ShouldEndRunningDownloads()
    {
        // Arrange
        var cancelled = new TaskCompletionSource();
        _downloadManagerMock
            .Setup(m => m.ExecuteJobAsync(It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DownloadJob _, IProgress<double> _, CancellationToken token) =>
            {
                token.Register(cancelled.SetResult);
                await cancelled.Task;
                return CreateResult(false);
            });
        var manager = CreateManager(maxParallelDownloads: 1);
        manager.QueueJob(CreateJob("A"));
        await WaitForConditionAsync(() => manager.GetActiveDownloads().Single().Status == DownloadStatus.Downloading, TimeSpan.FromSeconds(10), "it runs");
        await Task.Delay(50);

        // Act: Jellyfin restarts, but its process goes on
        manager.Dispose();
        _manager = null;

        // Assert
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task IsPending_ShouldBeTrue_UntilTheDownloadHasEnded()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        const string Video = "/media/Show/S01E01.mkv";

        // Act
        var before = manager.IsPending(Video);
        manager.QueueJob(CreateJobWithFile("A", Video));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var (during, another) = (manager.IsPending(Video), manager.IsPending("/media/Show/S01E02.mkv"));
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(() => manager.GetActiveDownloads().All(d => d.Status == DownloadStatus.Finished), TimeSpan.FromSeconds(10), "the download finished");

        // Assert
        Assert.Equal((false, true, false, false), (before, during, another, manager.IsPending(Video)));
    }

    [Fact]
    public void QueueJob_ShouldQueueTheSameJobOnce_WhenTwoRunsQueueItAtTheSameTime()
    {
        // Arrange - the scheduled task and a manual run find the same item at the same moment.
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        using var start = new Barrier(8);

        // Act
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ =>
        {
            var job = CreateJobWithFile("A", "/media/Show/S01E01.mkv");
            start.SignalAndWait();
            manager.QueueJob(job);
        });

        // Assert
        Assert.Single(manager.GetActiveDownloads());

        jobs.FinishA.SetResult();
    }

    [Fact]
    public async Task QueueJob_ShouldQueueTheSameItemAgain_OnceTheFirstJobHasFinished()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var jobs = SetupBlockingJobs();
        manager.QueueJob(CreateJobWithFile("A", "/media/Show/S01E01.mkv"));
        await jobs.StartedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        jobs.FinishA.SetResult();
        await WaitForConditionAsync(
            () => manager.GetActiveDownloads().All(d => d.Status == DownloadStatus.Finished),
            TimeSpan.FromSeconds(10),
            "the first download finished");

        // Act - e.g. the user deleted the file and downloads it again.
        manager.QueueJob(CreateJobWithFile("A", "/media/Show/S01E01.mkv"));

        // Assert
        Assert.Equal(2, manager.GetActiveDownloads().Count());
    }

    [Fact]
    public void PlannedPaths_ShouldTellJobsOfTheSameItemWithOtherFilesApart()
    {
        // Arrange
        var video = CreateJobWithFile("A", "/media/Film/Film.mkv");
        var audio = CreateJobWithFile("A", "/media/Film/Film.eng.mka");

        // Act
        var overlaps = DownloadQueueManager.PlannedPaths(video).Overlaps(DownloadQueueManager.PlannedPaths(audio));

        // Assert
        Assert.False(overlaps);
    }

    private static DownloadJob CreateJobWithFile(string title, string destinationPath, string itemId = "test-item")
    {
        var job = CreateJob(title, itemId);
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://example.org/video.mp4", DestinationPath = destinationPath });
        return job;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HoldLibraryScan_ShouldScanOnce_WhenDownloadsAreFasterThanWhoQueuesThem(bool lastOneRunsOn)
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);
        var last = new TaskCompletionSource();
        _downloadManagerMock
            .Setup(x => x.ExecuteJobAsync(It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DownloadJob job, IProgress<double> _, CancellationToken _) =>
            {
                if (job.Title == "3" && lastOneRunsOn)
                {
                    await last.Task;
                }

                return CreateResult(true);
            });
        bool HaveEnded(int count) => manager.GetActiveDownloads().Count(download => download.Status == DownloadStatus.Finished) == count;

        // Act
        var holder = manager.HoldLibraryScan();
        foreach (var number in Enumerable.Range(1, 3))
        {
            manager.QueueJob(CreateJob($"{number}"));
            if (number < 3 || !lastOneRunsOn)
            {
                await WaitForConditionAsync(() => HaveEnded(number), TimeSpan.FromSeconds(10), $"download {number}");
            }
        }

        await Task.Delay(50);
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Never);
        holder.Dispose();
        holder.Dispose();
        last.SetResult();

        // Assert
        await WaitForConditionAsync(() => HaveEnded(3), TimeSpan.FromSeconds(10), "the last download");
        await Task.Delay(50);
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Once);

        // The next one can still hold it back, although the first one was released twice
        using var next = manager.HoldLibraryScan();
        manager.QueueJob(CreateJob("4"));
        await WaitForConditionAsync(() => HaveEnded(4), TimeSpan.FromSeconds(10), "another download");
        await Task.Delay(50);
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Once);
    }

    [Fact]
    public async Task HoldLibraryScan_ShouldNotScan_WhenNothingWasDownloaded()
    {
        // Arrange
        var manager = CreateManager(maxParallelDownloads: 1);

        // Act
        manager.HoldLibraryScan().Dispose();
        await Task.Delay(20);

        // Assert
        _libraryManagerMock.Verify(x => x.QueueLibraryScan(), Times.Never);
    }
}
