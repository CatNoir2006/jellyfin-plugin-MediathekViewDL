using System.Net;
using Broadcasters.Api;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Api.Controller;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// What a run tells the user about the entries it found.
/// </summary>
public sealed class SubscriptionRunLogTests
{
    private readonly Mock<IMediathekViewApiClient> _apiClientMock = new();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<IDownloadQueueManager> _queueMock = new();
    private readonly Mock<ILocalMediaScanner> _scannerMock = new();
    private readonly Mock<IArteClient> _arteMock = new();
    private readonly Mock<ISubscriptionRunRepository> _runRepositoryMock = new();
    private readonly PluginConfiguration _configuration = new() { Paths = { DefaultDownloadPath = "/abo" } };
    private readonly IConfigurationProvider _configurationProvider;
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Karambolage" };

    public SubscriptionRunLogTests()
    {
        _configurationProvider = Mock.Of<IConfigurationProvider>(provider => provider.Configuration == _configuration && provider.ConfigurationOrNull == _configuration);
        _runRepositoryMock.Setup(x => x.GetLatestAsync()).ReturnsAsync([]);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldExplainEveryEntry()
    {
        // Arrange
        _subscription.Download = new DownloadSettings { SelectedAudioLanguages = ["deu"], EnhancedDuplicateDetection = true };
        _historyMock.Setup(x => x.ContainsAsync(It.IsAny<Guid>(), "Das Rad (S01/E02)", It.IsAny<IEnumerable<string>>())).ReturnsAsync(true);
        var library = new LocalEpisodeCache();
        library.Add(1, 3, null, "/abo/Karambolage/Staffel 1/S01E03 - Die Mütze.mkv");
        _scannerMock.Setup(x => x.ScanDirectory(It.IsAny<string>(), It.IsAny<string>())).Returns(library);
        _queueMock.Setup(x => x.QueueJob(It.Is<DownloadJob>(job => job.ItemId == "Der Hut (S01/E05)"), _subscription.Id)).Returns(QueueResult.AlreadyQueued);
        _queueMock.Setup(x => x.QueueJob(It.Is<DownloadJob>(job => job.ItemId == "Der Schal (S01/E06)"), _subscription.Id)).Returns(QueueResult.NameTaken);

        // Act
        var (count, run) = await RunAsync(
            CreateEntry("Das Brot (S01/E01)"),
            CreateEntry("Das Rad (S01/E02)"),
            CreateEntry("Die Mütze (S01/E03)"),
            CreateEntry("Das Brot (S01/E01) (Audiodeskription)"),
            CreateEntry("Das Brot (S01/E01) (Originalversion)"),
            CreateEntry("Der Hut (S01/E05)"),
            CreateEntry("Der Schal (S01/E06)"),
            CreateEntry("Die Ente (S01/E04)") with { VideoUrls = [] });

        // Assert
        Assert.Equal(
            [
                "New S01E01 - Das Brot: S01E01 - Das Brot.mkv",
                "Existing S01E02 - Das Rad: Steht schon im Download-Verlauf",
                "Existing S01E03 - Die Mütze: Datei ist schon da: S01E03 - Die Mütze.mkv",
                "Skipped Das Brot (S01/E01) (Audiodeskription): Fassung mit Audiodeskription, im Abo ausgeschaltet",
                "Skipped Das Brot (S01/E01) (Originalversion): Sprache ist im Abo nicht ausgewählt: Originalversion",
                "Existing S01E05 - Der Hut: Ist schon in der Download-Warteschlange",
                "Waiting S01E06 - Der Schal: Unter demselben Namen lädt noch eine andere Sprache, der nächste Lauf versucht es wieder",
                "Failed S01E04 - Die Ente: Keine Videoadresse passt zu den Qualitätseinstellungen",
            ],
            run.GetLog().Select(entry => $"{entry.Outcome} {entry.Title}: {entry.Text}"));
        Assert.Equal((1, null), (count, run.ErrorMessage));

        // Assert: the audio description and the original belong to the first episode, and nobody wants to know more than that it is new
        Assert.Equal(
            (6, 1, 3, 0, 1, 1),
            (run.Total, run.Count(RunOutcome.New), run.Count(RunOutcome.Existing), run.Count(RunOutcome.Skipped), run.Count(RunOutcome.Waiting), run.Count(RunOutcome.Failed)));
        Assert.Equal(3, run.GetLog().GroupBy(entry => entry.Episode).Max(episode => episode.Count()));
        Assert.All(run.GetLog(), entry => Assert.Equal(("ARD", "https://www.ard.de/karambolage/"), (entry.Channel, entry.WebsiteUrl)));
        Assert.NotNull(_subscription.LastDownloadedTimestamp);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldNotNoteADownload_WhenNothingWasQueued()
    {
        // Arrange
        _queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Returns(QueueResult.AlreadyQueued);

        // Act
        var (count, _) = await RunAsync(CreateEntry("Das Brot (S01/E01)"));

        // Assert
        Assert.Equal((0, null), (count, _subscription.LastDownloadedTimestamp));
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldQueueEachEpisode_BeforeItLooksAtTheNextOne()
    {
        // Arrange: looking into the videos takes long, and the user ends the run meanwhile
        using var cancellation = new CancellationTokenSource();
        var steps = new List<string>();
        _queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback((DownloadJob job, Guid? _) => steps.Add($"queued {job.ItemId}"));
        var selectorMock = new Mock<IVideoQualitySelector>();
        selectorMock
            .Setup(x => x.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken token) =>
            {
                steps.Add("looked");
                if (steps.Count > 2)
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }

                return urls;
            });

        // Act
        SetEntries(CreateEntry("Eins"), CreateEntry("Zwei"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateProcessor(selectorMock.Object).ProcessSubscriptionAsync(_subscription, new SubscriptionRun(_subscription.Id, "Abo"), cancellation.Token));

        // Assert: what is queued by then is downloaded
        Assert.Equal(["looked", "queued Eins", "looked"], steps);
        Assert.NotNull(_subscription.LastDownloadedTimestamp);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("check")]
    [InlineData("probe")]
    public async Task ProcessSubscriptionAsync_ShouldStopAtOnce_WhenTheUserEndsTheRun(string stage)
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        SetEntries(Enumerable.Range(1, 5).Select(i => CreateEntry($"Folge {i}")).ToArray());
        if (stage == "search")
        {
            // The client reports it like any other error.
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .Callback(cancellation.Cancel)
                .ThrowsAsync(new MediathekApiException("unexpected", new OperationCanceledException()));
        }

        _historyMock
            .Setup(x => x.ContainsAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<IEnumerable<string>>()))
            .Callback(() =>
            {
                if (stage == "check")
                {
                    cancellation.Cancel();
                }
            })
            .ReturnsAsync(stage == "check");
        var ffmpegMock = new Mock<IFFmpegService>();
        ffmpegMock
            .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ThrowsAsync(new OperationCanceledException());
        _subscription.Download = new DownloadSettings { SkipVideoQualityProbing = false };
        var run = new SubscriptionRun(_subscription.Id, "Abo");

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateProcessor(new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), ffmpegMock.Object)).ProcessSubscriptionAsync(_subscription, run, cancellation.Token));

        // Assert
        Assert.Null(run.ErrorMessage);
        Assert.Equal(stage == "check" ? 1 : 0, run.GetLog().Count);
        _queueMock.Verify(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldNotQueueAnything_AfterTheUserEndedTheRun()
    {
        // Arrange: nothing that is asked for the address notices it
        using var cancellation = new CancellationTokenSource();
        SetEntries(CreateEntry("Eins"));
        var selectorMock = new Mock<IVideoQualitySelector>();
        selectorMock
            .Setup(x => x.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateProcessor(selectorMock.Object).ProcessSubscriptionAsync(_subscription, new SubscriptionRun(_subscription.Id, "Abo"), cancellation.Token));

        // Assert
        _queueMock.Verify(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>()), Times.Never);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldLetTheLibraryScanWait_UntilItHasQueuedEverything()
    {
        // Arrange
        var steps = new List<string>();
        var holderMock = new Mock<IDisposable>();
        holderMock.Setup(x => x.Dispose()).Callback(() => steps.Add("released"));
        _queueMock.Setup(x => x.HoldLibraryScan()).Callback(() => steps.Add("held")).Returns(holderMock.Object);
        _queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback(() => steps.Add("queued"));

        // Act
        await RunAsync(CreateEntry("Eins"), CreateEntry("Zwei"));

        // Assert
        Assert.Equal(["held", "queued", "queued", "released"], steps);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldQueueAllVersionsOfAnEpisodeTogether()
    {
        // Arrange: the soundtrack is named after the video, so it must not be planned while that one is in the queue
        var isQueued = false;
        var queuedBefore = new List<bool>();
        _queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback(() => isQueued = true);
        var selectorMock = new Mock<IVideoQualitySelector>();
        selectorMock
            .Setup(x => x.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .Callback(() => queuedBefore.Add(isQueued))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls);
        SetEntries(CreateArteEntry("VA-STA", "de"), CreateArteEntry("VF-STF", "fr"));

        // Act
        await CreateProcessor(selectorMock.Object).ProcessSubscriptionAsync(_subscription, new SubscriptionRun(_subscription.Id, "Abo"), CancellationToken.None);

        // Assert
        Assert.Equal([false, false], queuedBefore);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(3, "Die Suche ist fehlgeschlagen: MediathekView antwortet mit Fehler 503")] // the first page is better than nothing
    public async Task ProcessSubscriptionAsync_ShouldTell_WhenTheSearchBreaksOff(int total, string expected)
    {
        // Arrange
        _configuration.Search = new() { PageSize = 1, MaxPages = 5 };
        _apiClientMock
            .SetupSequence(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = total }, Groups = [ResultGroupDto.FromSingleVersion(CreateEntry("Das Brot"))] })
            .ThrowsAsync(new MediathekApiException("down", HttpStatusCode.ServiceUnavailable));
        var run = new SubscriptionRun(_subscription.Id, "Abo");

        // Act
        await CreateProcessor().ProcessSubscriptionAsync(_subscription, run, CancellationToken.None);

        // Assert
        Assert.Equal((expected, 1), (run.ErrorMessage ?? string.Empty, run.Count(RunOutcome.New)));
    }

    [Theory]
    [InlineData(false, "Waiting: arte hat noch nicht geantwortet, der nächste Lauf versucht es wieder")]
    [InlineData(true, "Existing: Steht schon im Download-Verlauf")] // needs no answer any more
    public async Task ProcessSubscriptionAsync_ShouldTellWhichProgrammesWaitForArte(bool isInHistory, string expected)
    {
        // Arrange: arte does not answer
        _historyMock.Setup(x => x.ContainsAsync(It.IsAny<Guid>(), "VA-STA", It.IsAny<IEnumerable<string>>())).ReturnsAsync(isInHistory);
        _subscription.Download = new DownloadSettings { SearchArteLanguages = true };

        // Act
        var (_, run) = await RunAsync(CreateArteEntry("VA-STA", "de"), CreateEntry("Das Brot"));

        // Assert
        Assert.Equal([expected, "New: Das Brot.mkv"], run.GetLog().Select(entry => $"{entry.Outcome}: {entry.Text}"));
    }

    [Theory]
    [InlineData(false, false, "Waiting: Erst ab 16: arte gibt die Sendung nur von 22 bis 6 Uhr frei, ein Lauf in dieser Zeit lädt sie", true)]
    [InlineData(true, false, "New: Das Brot.mkv", false)]
    [InlineData(false, true, "Existing: Steht schon im Download-Verlauf", false)]
    public async Task ProcessSubscriptionAsync_ShouldSkipByDay_WhatArteOnlyShowsAtNight(bool isWantedByDay, bool isInHistory, string expected, bool isHintExpected)
    {
        // Arrange
        _subscription.Download = new DownloadSettings { SearchArteLanguages = true, DownloadAgeRestrictedByDay = isWantedByDay };
        _arteMock.Setup(x => x.GetVersionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new AgeRestrictionException());
        _historyMock.Setup(x => x.ContainsAsync(It.IsAny<Guid>(), "VA-STA", It.IsAny<IEnumerable<string>>())).ReturnsAsync(isInHistory);

        // Act
        var (_, run) = await RunAsync(CreateArteEntry("VA-STA", "de"), CreateArteEntry("VFAUD", "fr"), CreateEntry("Der Hut"));

        // Assert: other broadcasters are not affected, and what the subscription does not want is not missing
        Assert.Equal(new[] { expected, "New: Der Hut.mkv", "Skipped: Fassung mit Audiodeskription, im Abo ausgeschaltet" }.Order(), run.GetLog().Select(entry => $"{entry.Outcome}: {entry.Text}").Order());
        Assert.Equal(
            isHintExpected ? "Eine Sendung ab 16 übersprungen, arte gibt sie nur von 22 bis 6 Uhr frei. Die geplante Aufgabe „Mediathek Abo-Downloader“ muss in dieser Zeit laufen, z. B. um 23 Uhr." : null,
            run.ErrorMessage);
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldExplainTheVersions_OfAnArteProgramme()
    {
        // Act: the original is listed on every page, and one version repeats another one
        var (_, run) = await RunAsync(
            CreateArteEntry("VOF-STF", "fr"),
            CreateArteEntry("VOF-STA", "de"),
            CreateEntry("Das Brot (S01/E01)"),
            CreateEntry("Das Brot (S01/E01) (mit Untertitel)") with { SubtitleUrls = [] });

        // Assert
        Assert.Equal(
            [
                "Skipped Das Brot (S01/E01) (mit Untertitel): Dieselbe Fassung gibt es auch ohne eingebrannte Untertitel",
                "Skipped Das Brot [Französisch]: Ein anderer Eintrag hat dieselbe Tonspur",
                "New Das Brot [Französisch]: Das Brot.mkv",
                "New S01E01 - Das Brot [Deutsch]: S01E01 - Das Brot.mkv",
            ],
            run.GetLog().Select(entry => $"{entry.Outcome} {entry.Title}{(entry.Version is null ? string.Empty : $" [{entry.Version}]")}: {entry.Text}"));
    }

    [Theory]
    [InlineData("Das Brot (Audiodeskription)", 0, 1)]
    [InlineData("Das Brot (Audiodeskription)", 7, 2)] // called like its series, and broadcast a week later
    [InlineData("Das Rad", 0, 2)]
    [InlineData("Das Brot (S01/E02)", 0, 2)] // a whole season, published at once
    [InlineData("Das Brot (S01/E01) (Audiodeskription)", 0, 1)]
    public async Task ProcessSubscriptionAsync_ShouldKnowWhatBelongsToTheSameEpisode(string title, int daysLater, int expected)
    {
        // Act: other broadcasters list the audio description as if it had nothing to do with the rest
        var first = title.Contains("S01", StringComparison.Ordinal) ? "Das Brot (S01/E01)" : "Das Brot";
        var (_, run) = await RunAsync(CreateEntry(first), CreateEntry(title) with { Timestamp = CreateEntry(title).Timestamp.AddDays(daysLater) });

        // Assert
        Assert.Equal((expected, 2, expected), (run.Total, run.GetLog().Count, run.GetLog().Select(entry => entry.Episode).Distinct().Count()));
    }

    [Fact]
    public async Task ProcessSubscriptionAsync_ShouldSayWhyAVirtualSubscriptionLoadsNothing()
    {
        // Arrange
        _subscription.IsVirtual = true;

        // Act
        var (count, run) = await RunAsync(CreateEntry("Das Brot"));

        // Assert
        Assert.Equal((0, 0), (count, run.Total));
        Assert.StartsWith("Ein virtuelles Abo", run.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void RunTexts_ShouldBeGerman_ForEveryReason()
    {
        // Arrange: the text of the server's log is only the fallback
        const string Fallback = "fallback";
        var entry = CreateEntry("Das Brot");
        var version = new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(new VideoInfo { Title = "Das Brot", Topic = "Karambolage" }));

        // Act
        var texts = Enum.GetValues<SkipReason>().Select(reason => RunTexts.Of(new SkippedVersion(entry, reason, Fallback) { Language = "fra" }))
            .Concat(Enum.GetValues<ExistenceReason>().Select(reason => RunTexts.Of(new ExistingVersion(version, reason, Fallback, "/abo/Das Brot.mkv"))))
            .Concat(Enum.GetValues<JobFailure>().Select(reason => RunTexts.Of(new JobResult(null, reason, Fallback))))
            .ToList();

        // Assert
        Assert.DoesNotContain(Fallback, texts);
        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.Contains("Sprache ist im Abo nicht ausgewählt: Französisch", texts);
    }

    [Fact]
    public void RunTexts_ShouldNotShowTheEnglishErrors_OfTheSearch()
    {
        // Act
        var texts = new Exception[]
        {
            new MediathekApiException("english", HttpStatusCode.BadGateway),
            new MediathekApiException("english"),
            new MediathekApiException("english", new TaskCanceledException()),
            new MediathekConnectionException("english"),
            new MediathekParsingException("english"),
        }.Select(RunTexts.Of).ToList();

        // Assert
        Assert.Equal(["MediathekView antwortet mit Fehler 502", "Die Anfrage an MediathekView ist fehlgeschlagen, Näheres steht im Server-Log", "MediathekView antwortet nicht", "MediathekView ist nicht erreichbar", "Die Antwort von MediathekView ist nicht lesbar"], texts);
    }

    [Fact]
    public async Task Controller_ShouldStartShowAndEndRuns()
    {
        // Arrange
        _configuration.Subscriptions.Add(_subscription);
        var run = new SubscriptionRun(_subscription.Id, "Karambolage");
        run.Start();
        run.AddEpisode("Die Ente", [CreateEntry("Die Ente")]);
        run.Report(RunStage.Checking, 1, 2);
        run.Note(RunOutcome.New, CreateEntry("Das Brot"), "Das Brot.mkv");
        run.Note(RunOutcome.Existing, CreateEntry("Das Rad"), "Steht schon im Download-Verlauf");
        var runnerMock = new Mock<ISubscriptionRunner>();
        runnerMock.Setup(x => x.Start(_subscription)).Returns(run);
        runnerMock.Setup(x => x.GetRuns()).Returns([run]);
        runnerMock.Setup(x => x.Cancel(run.Id)).Returns(true);
        var controller = new SubscriptionsController(_configurationProvider, _historyMock.Object, Mock.Of<ISubscriptionProcessor>(), runnerMock.Object, _runRepositoryMock.Object);

        // Act
        var started = Assert.IsType<SubscriptionRunDto>(Assert.IsType<AcceptedResult>(controller.StartRun(_subscription.Id).Result).Value);
        var listed = Assert.Single(Assert.IsAssignableFrom<IEnumerable<SubscriptionRunDto>>(Assert.IsType<OkObjectResult>((await controller.GetRuns()).Result).Value));
        var shown = Assert.IsType<SubscriptionRunDto>(Assert.IsType<OkObjectResult>((await controller.GetRun(run.Id)).Result).Value);
        var rest = Assert.IsType<SubscriptionRunDto>(Assert.IsType<OkObjectResult>((await controller.GetRun(run.Id, from: 1)).Result).Value);

        // Assert
        Assert.Equal((run.Id, RunStatus.Running, RunStage.Checking, 65d), (started.Id, started.Status, started.Stage, started.Progress));
        Assert.Equal((3, 1, 1, 0, 0, 0), (listed.Total, listed.New, listed.Existing, listed.Skipped, listed.Failed, listed.Waiting));
        Assert.Null(listed.Log);
        Assert.Null(listed.EndedAt);
        Assert.Equal(["Das Brot", "Das Rad"], shown.Log!.Select(entry => entry.Title));
        Assert.Equal("Das Rad", Assert.Single(rest.Log!).Title);
        Assert.IsType<NoContentResult>(controller.CancelRun(run.Id));
        Assert.IsType<NotFoundObjectResult>(controller.StartRun(Guid.NewGuid()).Result);
        Assert.IsType<NotFoundObjectResult>((await controller.GetRun(Guid.NewGuid())).Result);
        Assert.IsType<NotFoundObjectResult>(controller.CancelRun(Guid.NewGuid()));
    }

    [Fact]
    public void Controller_ShouldKeepTheTimeOfTheLastDownload_WhenARunEndedWhileTheUserWasEditing()
    {
        // Arrange
        var time = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        var configuration = new PluginConfiguration();
        configuration.Subscriptions.Add(new Subscription { Id = _subscription.Id, Name = "Karambolage", LastDownloadedTimestamp = time });
        var provider = Mock.Of<IConfigurationProvider>(x => x.Configuration == configuration && x.TrySave() == true);
        var controller = new SubscriptionsController(provider, _historyMock.Object, Mock.Of<ISubscriptionProcessor>(), Mock.Of<ISubscriptionRunner>(), _runRepositoryMock.Object);

        // Act
        controller.UpdateSubscription(_subscription.Id, new Subscription { Name = "Karambolage neu" });

        // Assert
        var saved = Assert.Single(configuration.Subscriptions);
        Assert.Equal(("Karambolage neu", time), (saved.Name, saved.LastDownloadedTimestamp));
    }

    [Fact]
    public async Task Controller_ShouldAlsoShowTheRuns_ThatHaveEnded()
    {
        // Arrange: one run is still in the memory, although it was saved right now, and one subscription does not exist any more
        _configuration.Subscriptions.Add(_subscription);
        var run = new SubscriptionRun(_subscription.Id, "Karambolage");
        run.Start();
        run.End(RunStatus.Finished);
        SubscriptionRunRecord Create(Guid id, Guid subscriptionId) => new()
        {
            Id = id,
            SubscriptionId = subscriptionId,
            Status = RunStatus.Finished,
            StartedAt = DateTime.UtcNow,
            EndedAt = DateTime.UtcNow,
            New = 1,
            Entries = 
            [
                new SubscriptionRunRecordEntry { Outcome = RunOutcome.Existing, Title = "Das Rad", BroadcastAt = DateTime.UtcNow },
                new SubscriptionRunRecordEntry { Outcome = RunOutcome.New, Title = "Das Brot", Version = "Deutsch", Episode = "1", BroadcastAt = DateTime.UtcNow },
            ],
        };
        var older = Create(Guid.NewGuid(), _subscription.Id);
        _runRepositoryMock.Setup(x => x.GetLatestAsync()).ReturnsAsync([Create(run.Id, _subscription.Id), Create(Guid.NewGuid(), Guid.NewGuid())]);
        _runRepositoryMock.Setup(x => x.GetAllAsync(_subscription.Id)).ReturnsAsync([older]);
        _runRepositoryMock.Setup(x => x.FindAsync(older.Id)).ReturnsAsync(older);
        var controller = new SubscriptionsController(_configurationProvider, _historyMock.Object, Mock.Of<ISubscriptionProcessor>(), Mock.Of<ISubscriptionRunner>(x => x.GetRuns() == new[] { run }), _runRepositoryMock.Object);

        // Act
        var latest = Assert.IsAssignableFrom<IEnumerable<SubscriptionRunDto>>(Assert.IsType<OkObjectResult>((await controller.GetRuns()).Result).Value);
        var all = Assert.IsAssignableFrom<IEnumerable<SubscriptionRunDto>>(Assert.IsType<OkObjectResult>((await controller.GetRunsOf(_subscription.Id)).Result).Value);
        var shown = Assert.IsType<SubscriptionRunDto>(Assert.IsType<OkObjectResult>((await controller.GetRun(older.Id, from: 1)).Result).Value);

        // Assert
        Assert.Equal(run.Id, Assert.Single(latest).Id);
        Assert.Equal((older.Id, 1, null), Assert.Single(all) is { } known ? (known.Id, known.New, known.Log) : default);
        Assert.Equal((RunOutcome.New, "1", "Das Brot", "Deutsch"), Assert.Single(shown.Log!) is { } entry ? (entry.Outcome, entry.Episode, entry.Title, entry.Version) : default);
    }

    [Fact]
    public async Task Controller_ShouldExplainATest_WithoutDownloadingAnything()
    {
        // Arrange
        SetEntries(CreateEntry("Das Brot (S01/E01)"), CreateEntry("Das Brot (S01/E01) (Audiodeskription)"));
        var controller = new SubscriptionsController(_configurationProvider, _historyMock.Object, CreateProcessor(), Mock.Of<ISubscriptionRunner>(), _runRepositoryMock.Object);

        // Act
        var tested = Assert.IsType<SubscriptionTestDto>(Assert.IsType<OkObjectResult>((await controller.TestRun(_subscription, CancellationToken.None)).Result).Value);
        var items = Assert.IsType<List<ResultItemDto>>(Assert.IsType<OkObjectResult>((await controller.TestSubscription(_subscription, CancellationToken.None)).Result).Value);

        // Assert
        Assert.Contains("S01E01 - Das Brot.mkv", Assert.Single(tested.Items).Description, StringComparison.Ordinal);
        Assert.Equal("Fassung mit Audiodeskription, im Abo ausgeschaltet", Assert.Single(tested.Run.Log!).Text);
        Assert.Equal((RunStatus.Finished, 1, 1), (tested.Run.Status, tested.Run.Total, tested.Run.Skipped));
        Assert.Equal(tested.Items.Select(item => item.Id), items.Select(item => item.Id));
        _queueMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Controller_ShouldStillAnswerWithTheNumber_WhenItWaitsForTheRun()
    {
        // Arrange
        _configuration.Subscriptions.Add(_subscription);
        SetEntries(CreateEntry("Eins"), CreateEntry("Zwei"));
        using var runner = SubscriptionProcessorFactory.CreateRunner(CreateProcessor(), _configurationProvider);
        var controller = new SubscriptionsController(_configurationProvider, _historyMock.Object, Mock.Of<ISubscriptionProcessor>(), runner, _runRepositoryMock.Object);

        // Act
        var works = await controller.ProcessSubscription(_subscription.Id, CancellationToken.None);
        _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("broken"));
        var fails = await controller.ProcessSubscription(_subscription.Id, CancellationToken.None);

        // Assert
        Assert.Equal(2, Assert.IsType<OkObjectResult>(works.Result).Value);
        Mock.Get(_configurationProvider).Verify(provider => provider.TrySave(), Times.Exactly(2));
        Assert.Equal((StatusCodes.Status500InternalServerError, "Unerwarteter Fehler, Näheres steht im Server-Log: broken"), Assert.IsType<ObjectResult>(fails.Result) is { } error ? (error.StatusCode, error.Value) : default);
    }

    private static ResultItemDto CreateEntry(string title) => new()
    {
        Id = title,
        Channel = "ARD",
        Topic = "Karambolage",
        Title = title,
        Description = string.Empty,
        Duration = TimeSpan.FromMinutes(10),
        Timestamp = new DateTimeOffset(2026, 12, 24, 19, 15, 0, TimeSpan.Zero),
        WebsiteUrl = "https://www.ard.de/karambolage/",
        VideoUrls = [new VideoUrlDto { Url = $"https://ard.de/{Uri.EscapeDataString(title)}.mp4", Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };

    private static ResultItemDto CreateArteEntry(string code, string page) => CreateEntry("Das Brot") with
    {
        Id = code,
        Channel = $"ARTE.{page.ToUpperInvariant()}",
        WebsiteUrl = $"https://www.arte.tv/{page}/videos/125457-046-A/karambolage/",
        VideoUrls = [new VideoUrlDto { Url = $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}/125457-046-A.m3u8", Quality = 2 }],
    };

    private void SetEntries(params ResultItemDto[] entries) => _apiClientMock
        .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = entries.Length }, Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList() });

    private SubscriptionProcessor CreateProcessor(IVideoQualitySelector? qualitySelector = null) => SubscriptionProcessorFactory.Create(
        _apiClientMock.Object,
        new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
        _configurationProvider,
        _scannerMock.Object,
        history: _historyMock.Object,
        queue: _queueMock.Object,
        qualitySelector: qualitySelector,
        arteClient: _arteMock.Object);

    private async Task<(int Count, SubscriptionRun Run)> RunAsync(params ResultItemDto[] entries)
    {
        SetEntries(entries);
        var run = new SubscriptionRun(_subscription.Id, _subscription.Name);
        return (await CreateProcessor().ProcessSubscriptionAsync(_subscription, run, CancellationToken.None), run);
    }
}
