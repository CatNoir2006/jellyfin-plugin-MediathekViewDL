using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.History;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Different programmes with the same title. With a real history and real files.
/// </summary>
public sealed class SameTitleTests : IDisposable
{
    private readonly HistoryDatabase _database = new();
    private readonly DbDownloadHistoryRepository _history;
    private readonly Dictionary<string, MediaMetadata> _notes = [];
    private readonly Mock<IEmbeddedMetadataReader> _readerMock = new();
    private readonly HashSet<string> _pending = [];
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Arte", Download = new DownloadSettings { MaxHeight = 720 } };
    private bool _isUnreadable;
    private SubscriptionRun _run = new(Guid.NewGuid(), "Abo");

    public SameTitleTests()
    {
        using var context = _database.CreateDbContext();
        context.Database.EnsureCreated();
        _history = new DbDownloadHistoryRepository(_database);
        _readerMock
            .Setup(x => x.TryReadAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? path, CancellationToken _) => new EmbeddedMetadata(_isUnreadable ? null : _notes.GetValueOrDefault(path!), _isUnreadable));
    }

    public void Dispose()
    {
        _history.Dispose();
        _database.Dispose();
    }

    [Theory]
    [InlineData("282 01.12.|283 08.12.", "K - 2026-12-08.mkv K.mkv")]
    [InlineData("282 01.12., 283 08.12.", "K - 2026-12-08.mkv K.mkv")] // both in one run
    [InlineData("282 01.12., 283 08.12., 284 08.12.", "K - 2026-12-08 (084085-284-A).mkv K - 2026-12-08.mkv K.mkv")]
    [InlineData("282 01.12.|283 08.12.|284 08.12.", "K - 2026-12-08 (084085-284-A).mkv K - 2026-12-08.mkv K.mkv")]
    [InlineData("282 01.12., 282 01.12. VF|283 08.12.|283 08.12. VF", "K - 2026-12-08.fra.mka K - 2026-12-08.mkv K.fra.mka K.mkv")]
    [InlineData("282 01.12.|283 08.12. VF|283 08.12.", "K - 2026-12-08.deu.default.mka K - 2026-12-08.mkv K.mkv")]
    [InlineData("282 01.12.|283 08.12. VAAUD", "K - 2026-12-08.[AD].deu.mka K.mkv")] // must not become a sound of the other one
    [InlineData("282 01.12.|283 08.12., 283 08.12. VAAUD", "K - 2026-12-08.[AD].deu.mka K - 2026-12-08.mkv K.mkv")]
    [InlineData("282 01.12.|283 08.12., 283 08.12. VF 100", "K - 2026-12-08.fra.mkv K - 2026-12-08.mkv K.mkv")] // a cut of its own
    [InlineData("282 01.12.|283 08.12. HD VOA, 283 08.12.", "K - 2026-12-08.mkv K.mkv")] // the better one is too large, the other one steps in
    [InlineData("282 01.12.|283 09.12. VF, 283 08.12.", "K - 2026-12-08.fra.mka K - 2026-12-08.mkv K.mkv")] // the date of the German page
    [InlineData("282 01.12.|282 01.12. VF|282 01.12. VE[ESP]", "K.fra.mka K.mkv K.spa.mka")] // the same programme
    [InlineData("282 01.12.|283", "K (084085-283-A).mkv K.mkv")] // no date
    [InlineData("ZDF1 01.12.|ZDF2 08.12. 100", "K - 2026-12-08.mkv K.mkv")] // another broadcaster, there the length tells it
    [InlineData("ZDF1 01.12., ZDF2 08.12. 100", "K - 2026-12-08.mkv K.mkv")]
    [InlineData("ZDF1 01.12.|ZDF2 08.12.", "K.mkv")] // listed twice
    [InlineData("ZDF1 08.12.|ZDF2 08.12. 100|ZDF3 08.12. 200", "K - 2026-12-08 00-30.mkv K - 2026-12-08.mkv K.mkv")]
    [InlineData("ZDF1 01.12.|ZDF2 01.12. VAAUD 100", "K.[AD].deu.mka K.mkv")] // a page of its own, but the same programme
    [InlineData("ZDF1 08.12.|ZDF2 08.12. 100|ZDF3 08.12. 200|ZDF4 08.12. 300", "K - 2026-12-08 (2).mkv K - 2026-12-08 00-30.mkv K - 2026-12-08.mkv K.mkv")]
    [InlineData("ZDF1|ZDF2 100", "K (2).mkv K.mkv")] // no date
    public async Task Run_ShouldSaveEveryProgramme(string runs, string expected)
    {
        foreach (var subscription in new[] { _subscription, _subscription with { Id = Guid.NewGuid(), IgnoreHistory = true } })
        {
            // Arrange
            foreach (var folder in _database.Folder.GetDirectories())
            {
                folder.Delete(recursive: true);
            }

            // Act
            foreach (var run in runs.Split('|'))
            {
                await RunAsync(run, subscription);
            }

            // Assert: and nothing more in the next run, whatever comes first
            Assert.Equal(expected, GetFiles());
            await RunAsync(string.Join(", ", runs.Split('|').SelectMany(run => run.Split(", ")).Distinct().Reverse()), subscription);
            Assert.Equal(expected, GetFiles());
        }
    }

    [Theory]
    [InlineData("282 01.12. VF|283 08.12. VF", "K - 2026-12-08.fra.mkv K.fra.mkv")] // the name has a language, although it is the only video
    [InlineData("282 01.12. VF|283 08.12.", "K - 2026-12-08.mkv K.fra.mkv")]
    [InlineData("282 01.12. VAAUD|283 08.12. VAAUD", "K - 2026-12-08 [AD].mkv K [AD].mkv")]
    [InlineData("282 01.12. DGS|283 08.12. DGS", "K - 2026-12-08 [DGS].mkv K [DGS].mkv")]
    public async Task Run_ShouldSaveEveryProgramme_AsAWholeVideo(string runs, string expected)
    {
        // Arrange
        var subscription = _subscription with { Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } };

        // Act: the second one was refused in every run
        foreach (var run in runs.Split('|').Append(runs.Split('|')[1]))
        {
            await RunAsync(run, subscription);
        }

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Theory]
    [InlineData("282 01.12. VAAUD|283 08.12. VAAUD", "K - 2026-12-08.[AD].deu.mka K.[AD].deu.mka")]
    [InlineData("282 01.12. DGS|283 08.12. DGS", "K - 2026-12-08 [DGS].mkv K [DGS].mkv")]
    public async Task Run_ShouldSaveEveryProgramme_WithoutANormalVersion(string runs, string expected)
    {
        // Act
        foreach (var run in runs.Split('|'))
        {
            await RunAsync(run, _subscription);
        }

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Fact]
    public async Task Run_ShouldNotTakeTheName_WhileASoundtrackOfAnotherProgrammeHasIt()
    {
        // Arrange: the user only deleted the video
        await RunAsync("282 01.12., 282 01.12. VF", _subscription);
        File.Delete(Path.Combine(_database.Folder.FullName, Title, Title + ".mkv"));

        // Act
        await RunAsync("283 08.12., 283 08.12. VF", _subscription);

        // Assert: Jellyfin would take it for a soundtrack of the new video
        Assert.Equal("K - 2026-12-08.fra.mka K - 2026-12-08.mkv K.fra.mka", GetFiles());
    }

    [Fact]
    public async Task Run_ShouldStayWithTheVideo_WhenAnotherProgrammeWasSavedNextToIt()
    {
        // Arrange: that is what an earlier version did with another programme in another language
        await RunAsync("282 01.12.", _subscription);
        var other = Path.Combine(_database.Folder.FullName, Title, Title + ".fra.mkv");
        await File.WriteAllTextAsync(other, string.Empty);
        _notes[other] = new MediaMetadata { Language = "fra", DurationSeconds = 157, WebsiteUrl = "https://www.arte.tv/fr/videos/084085-283-A/rendezvous-kultur/" };

        // Act
        await RunAsync("282 01.12. VE[ESP]", _subscription);

        // Assert
        Assert.Equal("K.fra.mkv K.mkv K.spa.mka", GetFiles());
    }

    [Fact]
    public async Task Run_ShouldTakeAnotherTitle_WhenOnlyTheNameOfTheNewVideoIsTaken()
    {
        // Arrange: the French version is there, and the German one of another programme next to it
        await RunAsync("282 01.12. VF", _subscription);
        var other = Path.Combine(_database.Folder.FullName, Title, Title + ".deu.mkv");
        await File.WriteAllTextAsync(other, string.Empty);
        _notes[other] = new MediaMetadata { Language = "deu", DurationSeconds = 157, WebsiteUrl = "https://www.arte.tv/de/videos/084085-283-A/rendezvous-kultur/" };

        // Act: it has another length, so it cannot only add its sound
        await RunAsync("282 01.12. 100", _subscription);

        // Assert
        Assert.Equal("K - 2026-12-01.mkv K.deu.mkv K.mkv", GetFiles());
    }

    [Fact]
    public async Task Run_ShouldLetItWait_WhenTheFileCannotBeReadHalfway()
    {
        // Arrange
        await RunAsync("282 01.12. VF", _subscription);
        for (var readable = 0; readable < 6; readable++)
        {
            var reads = 0;
            _readerMock
                .Setup(x => x.TryReadAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string? path, CancellationToken _) => ++reads > readable ? new EmbeddedMetadata(null, IsUnreadable: true) : new EmbeddedMetadata(_notes.GetValueOrDefault(path!)));
            _run = new SubscriptionRun(_subscription.Id, "Abo");

            // Act: it can stop answering at any time
            await RunAsync("282 01.12.", _subscription with { IgnoreHistory = true });

            // Assert
            Assert.Contains(Assert.Single(_run.GetLog()).Outcome, new[] { RunOutcome.Waiting, RunOutcome.New });
        }

        Assert.Equal("K.deu.default.mka K.mkv", GetFiles());
    }

    [Theory]
    [InlineData("Rendezvous Kultur 2.mkv", "Rendezvous Kultur.mkv")]
    [InlineData("Rendezvous Kultur. Teil 2.mkv", "Rendezvous Kultur.mkv")]
    [InlineData("Rendezvous Kultur.deu.vtt", "Rendezvous Kultur.mkv")]
    [InlineData("Rendezvous Kultur [KS].deu.mkv", "Rendezvous Kultur - 2026-12-08.mkv")]
    [InlineData("Rendezvous Kultur.deu.strm", "Rendezvous Kultur - 2026-12-08.mkv")]
    public async Task Run_ShouldOnlyLookAtFiles_WithTheSameTitle(string existing, string expected)
    {
        // Arrange: a file of another programme
        var path = Path.Combine(_database.Folder.CreateSubdirectory(Title).FullName, existing);
        await File.WriteAllTextAsync(path, string.Empty);
        _notes[path] = new MediaMetadata { Language = "deu", DurationSeconds = 157, WebsiteUrl = "https://www.arte.tv/de/videos/084085-282-A/rendezvous-kultur/" };

        // Act
        var job = Assert.Single(await RunAsync("283 08.12.", _subscription));

        // Assert
        Assert.Equal(expected, Path.GetFileName(job.DownloadItems.First().DestinationPath));
    }

    [Fact]
    public async Task PlaceAsync_ShouldWait_WhenAnotherProgrammeWasSavedMeanwhile()
    {
        // Arrange: its download ended after the title of this one was chosen
        await RunAsync("282 01.12.", _subscription);
        var entry = CreateEntry("283 08.12. VF");
        var info = await EnrichmentTestHelper.CreateService(CreateParser()).DescribeSingleItemAsync(entry, CancellationToken.None);
        var fileNames = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), CreateProvider(CreateConfiguration()), Mock.Of<ILibraryManager>());
        var factory = SubscriptionProcessorFactory.CreateJobFactory(fileNames, metadataReader: _readerMock.Object);

        // Act
        var placed = await factory.PlaceAsync(new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(info!)), JobSettings.ForSubscription(_subscription, false), CancellationToken.None);

        // Assert: its sound would be next to the wrong video
        Assert.Null(placed);
    }

    [Fact]
    public async Task ManualDownload_ShouldGetItsOwnName_InAnyLanguage()
    {
        // Arrange
        var first = await CreateManualAsync("282 01.12. VF");
        var path = first.Job!.DownloadItems.First().DestinationPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty);
        _notes[path] = first.Job.MediaMetadata!;

        // Act
        var second = await CreateManualAsync("283 08.12. VF");
        _isUnreadable = true;
        var unknown = await CreateManualAsync("283 08.12. VF");

        // Assert
        Assert.Equal((Title + ".fra.mkv", Title + " - 2026-12-08.fra.mkv"), (Path.GetFileName(path), Path.GetFileName(second.Job!.DownloadItems.First().DestinationPath)));
        Assert.Equal(JobFailure.VideoNotReady, unknown.Failure);
    }

    [Fact]
    public async Task Run_ShouldSaveAProgrammeOnce_ThatIsListedTwice()
    {
        // Act: "Suède : nouveau durcissement de la politique migratoire", 157 seconds each
        await RunAsync("134291-000-A 21.07.", _subscription);
        await RunAsync("134320-000-A 23.07., 134320-000-A 23.07. VF", _subscription);

        // Assert
        Assert.Equal("K.fra.mka K.mkv", GetFiles());
    }

    [Fact]
    public async Task Run_ShouldPutTheDateIntoEveryTitle()
    {
        // Arrange: Jellyfin would show both videos with the same name
        var subscription = _subscription with { Metadata = new MetadataSettings { CreateNfo = true, FileNameSuffix = " - arte", TitleRemovals = "Kultur" } };
        await RunAsync("282 01.12.", subscription);

        // Act
        var job = Assert.Single(await RunAsync("283 08.12.", subscription));

        // Assert
        Assert.Equal("Rendezvous Kultur - 2026-12-08", job.Title);
        Assert.Equal("Rendezvous - 2026-12-08", job.NfoMetadata!.Title);
        Assert.Equal("Rendezvous - 2026-12-08", job.MediaMetadata!.Title);
        Assert.Equal(Path.Combine("Rendezvous Kultur - 2026-12-08", "Rendezvous Kultur - 2026-12-08 - arte.mkv"), Path.GetRelativePath(_database.Folder.FullName, job.DownloadItems.First().DestinationPath));
    }

    [Theory]
    [InlineData("282 08.12., 283 08.12.", "K - 2026-12-08 (084085-283-A).mkv K - 2026-12-08.mkv")]
    [InlineData("ZDF1 08.12., ZDF2 08.12. 100", "K - 2026-12-08 - 00-30.mkv K - 2026-12-08.mkv")]
    public async Task Run_ShouldNotAddTheDateTwice(string runs, string expected)
    {
        // Arrange
        var subscription = _subscription with { Metadata = new MetadataSettings { AppendDateToTitle = true } };

        // Act
        await RunAsync(runs, subscription);

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Fact]
    public async Task Run_ShouldTellLinksApart()
    {
        // Arrange
        var subscription = _subscription with { Download = new DownloadSettings { UseStreamingUrlFiles = true } };

        // Act
        await RunAsync("282 01.12., 282 01.12. VF", subscription);
        await RunAsync("283 08.12., 283 08.12. VF", subscription);

        // Assert
        Assert.Equal("K - 2026-12-08.deu.strm K - 2026-12-08.fra.strm K.deu.strm K.fra.strm", GetFiles());
    }

    [Theory]
    [InlineData("084085-282-A", "K - 2026-12-08.mkv K.mkv")]
    [InlineData("084085-283-A", "K.mkv")]
    [InlineData(null, "K.mkv")] // nothing says that it is another one
    public async Task Run_ShouldLookAtTheFile_OfAnEarlierVersion(string? programme, string expected)
    {
        // Arrange: without the page, and not in the history
        var path = Path.Combine(_database.Folder.FullName, Title, Title + ".mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty);
        _notes[path] = new MediaMetadata { DurationSeconds = 157, DownloadUrl = programme is null ? "https://example.org/a.mp4" : $"https://arteptweb-a.akamaihd.net/am/{programme}_SQ_0_VA-STA_1.mp4" };

        // Act
        await RunAsync("283 08.12.", _subscription);

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Fact]
    public async Task Run_ShouldSaveTheNextEpisode_NextToAFileOfAnEarlierVersion()
    {
        // Arrange: version 0.8.5.0 did not note the language
        await RunAsync("ZDF1 01.12.", _subscription);
        Assert.Single(_notes).Value.Language = null;

        // Act
        await RunAsync("ZDF2 08.12. 100", _subscription);

        // Assert
        Assert.Equal("K - 2026-12-08.mkv K.mkv", GetFiles());
    }

    [Fact]
    public async Task Run_ShouldNotGoByTheVideoOfAnotherProgramme_ThatTheHistoryNames()
    {
        // Arrange: earlier versions of the plugin noted the file that was there as this programme. The French page has another title
        await RunAsync("282 01.12.", _subscription);
        await _history.AddAsync(new HistoryEpisode
        {
            SubscriptionId = _subscription.Id,
            GroupKey = "084085-283-A",
            GroupKeyOrigin = GroupKeyOrigin.Arte,
            Versions = [new HistoryVersion { ItemId = "old", Language = "deu", Files = [new HistoryFile { Path = Path.Combine(_database.Folder.FullName, Title, Title + ".mkv"), Type = FileType.Video, CreatedAt = DateTime.UtcNow }] }],
        });

        // Act
        await RunAsync("283 08.12. VF other", _subscription);

        // Assert
        Assert.Equal("Autre.mkv K.mkv", GetFiles());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Run_ShouldWait_WhenItCannotKnowWhoseTheNameIs(bool isPending, bool isUnreadable)
    {
        // Arrange
        await RunAsync("282 01.12.", _subscription);
        _isUnreadable = isUnreadable;
        if (isPending)
        {
            _pending.Add(Path.Combine(_database.Folder.FullName, Title, Title + ".mkv"));
        }

        // Act
        var waiting = await RunAsync("283 08.12.", _subscription);
        _pending.Clear();
        _isUnreadable = false;
        var next = await RunAsync("283 08.12.", _subscription);

        // Assert
        Assert.Empty(waiting);
        Assert.Single(next);
        Assert.Equal("K - 2026-12-08.mkv K.mkv", GetFiles());
    }

    [Theory]
    [InlineData("283 08.12.", "Rendezvous Kultur - 2026-12-08.mkv")]
    [InlineData("282 01.12.", "Rendezvous Kultur.mkv")]
    public async Task ManualDownload_ShouldGetItsOwnName(string picked, string expected)
    {
        // Arrange
        await RunAsync("282 01.12.", _subscription);
        var configuration = CreateConfiguration();
        var fileNames = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), CreateProvider(configuration), Mock.Of<ILibraryManager>());
        var entry = CreateEntry(picked);
        var info = await EnrichmentTestHelper.CreateService(CreateParser()).DescribeSingleItemAsync(entry, CancellationToken.None);
        var factory = SubscriptionProcessorFactory.CreateJobFactory(fileNames, metadataReader: _readerMock.Object);

        // Act
        var usual = await factory.CreateAsync(new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(info!)), JobSettings.ForManualDownload(configuration, false), CancellationToken.None);
        var chosen = await factory.CreateAsync(new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(info!)), JobSettings.ForManualDownload(configuration, false, new CustomPaths("/media", "Rendezvous.mkv", null)), CancellationToken.None);

        // Assert
        Assert.Equal(expected, Path.GetFileName(usual.Job!.DownloadItems.First().DestinationPath));
        Assert.Equal(Path.GetFileNameWithoutExtension(expected), usual.Job.MediaMetadata!.Title);
        Assert.Equal((Path.Combine("/media", "Rendezvous.mkv"), Title), (chosen.Job!.DownloadItems.First().DestinationPath, chosen.Job.MediaMetadata!.Title));
    }

    private const string Title = "Rendezvous Kultur";

    private async Task<JobResult> CreateManualAsync(string picked)
    {
        var configuration = CreateConfiguration();
        var fileNames = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), CreateProvider(configuration), Mock.Of<ILibraryManager>());
        var entry = CreateEntry(picked);
        var info = await EnrichmentTestHelper.CreateService(CreateParser()).DescribeSingleItemAsync(entry, CancellationToken.None);
        return await SubscriptionProcessorFactory.CreateJobFactory(fileNames, metadataReader: _readerMock.Object)
            .CreateAsync(new PlannedVersion(entry, DownloadPlanner.PlanManualDownload(info!)), JobSettings.ForManualDownload(configuration, false), CancellationToken.None);
    }

    private static VideoParser CreateParser() => new(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());

    private static IConfigurationProvider CreateProvider(PluginConfiguration configuration) =>
        Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration);

    private PluginConfiguration CreateConfiguration() => new() { Paths = { DefaultDownloadPath = _database.Folder.FullName } };

    private string GetFiles() => string.Join(' ', _database.Folder.GetFiles("*.*", SearchOption.AllDirectories)
        .Where(file => file.Extension is ".mkv" or ".mka" or ".strm")
        .Select(file => file.Name.Replace(Title, "K", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal));

    // Finds and saves what is listed: number of the programme, date, arte's code, 100 to 300 if it is longer, HD if it is too large.
    private async Task<List<DownloadJob>> RunAsync(string listed, Subscription subscription)
    {
        var entries = listed.Split(", ").Select(CreateEntry).ToList();
        var apiClientMock = new Mock<IMediathekViewApiClient>();
        apiClientMock
            .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { QueryInfo = new QueryInfoDto { TotalResults = entries.Count }, Groups = entries.Select(ResultGroupDto.FromSingleVersion).ToList() });
        var jobs = new List<DownloadJob>();
        var queueMock = new Mock<IDownloadQueueManager>();
        queueMock.Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>())).Callback((DownloadJob job, Guid? _) => jobs.Add(job));
        queueMock.Setup(x => x.IsPending(It.IsAny<string>())).Returns((string path) => _pending.Contains(path));
        var parser = CreateParser();
        var processor = SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            parser,
            CreateProvider(CreateConfiguration()),
            new LocalMediaScanner(Mock.Of<ILogger<LocalMediaScanner>>(), parser),
            history: _history,
            queue: queueMock.Object,
            metadataReader: _readerMock.Object);

        await processor.ProcessSubscriptionAsync(subscription with { Accessibility = new AccessibilitySettings { AllowAudioDescription = true, AllowSignLanguage = true } }, _run, CancellationToken.None);

        foreach (var job in jobs)
        {
            var path = job.DownloadItems.First().DestinationPath;
            if (File.Exists(path))
            {
                // It counts as downloaded, so it has to be this very one.
                Assert.True(_notes[path].WebsiteUrl is null || Programme.Of(_notes[path])!.IsOther(Programme.Of(job.MediaMetadata)!) == false, path);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, string.Empty);
                _notes[path] = job.MediaMetadata!;
            }

            await _history.AddAsync(HistoryEpisodeFactory.OfDownload(job, subscription.Id));
        }

        return jobs;
    }

    private static ResultItemDto CreateEntry(string listed)
    {
        var parts = listed.Split(' ');
        var programme = parts[0].Length == 3 ? $"084085-{parts[0]}-A" : parts[0];
        var isArte = !programme.StartsWith("ZDF", StringComparison.Ordinal);
        var code = parts.FirstOrDefault(part => part.StartsWith('V')) ?? "VA";
        var date = parts.FirstOrDefault(part => part.EndsWith('.'))?.Split('.');
        return new ResultItemDto
        {
            Id = $"{programme} {code}{(parts.Contains("DGS") ? " DGS" : string.Empty)}",
            HasSignLanguage = parts.Contains("DGS") ? true : null,
            Channel = isArte ? "ARTE.DE" : "ZDF",
            Topic = "Kultur News",
            Title = (parts.Contains("other") ? "Autre" : Title) + (code.EndsWith("AUD", StringComparison.Ordinal) ? " (Audiodeskription)" : string.Empty),
            Description = string.Empty,
            Duration = TimeSpan.FromSeconds(parts.Contains("300") ? 457 : parts.Contains("200") ? 357 : parts.Contains("100") ? 257 : 157),

            // Already the next day in Germany
            Timestamp = date is null ? default : new DateTimeOffset(2026, int.Parse(date[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(date[0], System.Globalization.CultureInfo.InvariantCulture), 23, 30, 0, TimeSpan.Zero).AddDays(-1),
            WebsiteUrl = !isArte ? $"https://www.zdf.de/{programme}" : $"https://www.arte.tv/{(code.Contains('A', StringComparison.Ordinal) ? "de" : "fr")}/videos/{programme}/rendezvous-kultur/",
            VideoUrls = [new VideoUrlDto { Url = !isArte ? $"https://zdf.de/{programme}.mp4" : $"https://manifest-arte.akamaized.net/Generate/{programme}/{code}-STA/{programme}.m3u8", Quality = parts.Contains("HD") ? 3 : 2 }],
            SubtitleUrls = [],
            ExternalIds = [],
        };
    }
}
