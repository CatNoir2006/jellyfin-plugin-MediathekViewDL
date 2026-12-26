using System.Collections.ObjectModel;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.History;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// A programme of arte whose pages appear one after another, each with its own title. With a real history and real files.
/// </summary>
public sealed class KnownVideoTests : IDisposable
{
    private const string FrenchName = "Le chant du canard";
    private const string GermanName = "Die Ente";

    private readonly HistoryDatabase _database = new();
    private readonly DbDownloadHistoryRepository _history;
    private readonly Dictionary<string, MediaMetadata> _notes = [];
    private readonly Mock<IEmbeddedMetadataReader> _readerMock = new();
    private bool _isUnreadable;
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Arte", Download = new DownloadSettings { MaxHeight = 720 }, Accessibility = new AccessibilitySettings { AllowAudioDescription = true, AllowSignLanguage = true } };

    public KnownVideoTests()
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
    [InlineData("VF", "VF, VA", "F.deu.default.mka F.mkv")]
    [InlineData("VF", "VF, VA, VE[ESP]", "F.deu.default.mka F.mkv F.spa.mka")]
    [InlineData("VF", "VF, VA 100", "F.deu.mkv F.mkv")] // another cut
    [InlineData("VF|VF, VA 100", "VF, VA 100, VE[ESP]", "F.deu.mkv F.mkv F.spa.mka")] // the sound fits to the French one
    [InlineData("VF", "VF, VAAUD", "F.[AD].deu.mka F.mkv")]
    [InlineData("VF", "VF, VA interview", "F.deu.default.mka F.mkv")] // the French page only calls it "Rencontre avec ..."
    [InlineData("VF", "VF, VA part", "F.deu.default.mka F.mkv")]
    [InlineData("VA", "VF, VA", "D.fra.mka D.mkv")]
    [InlineData("VF", "VA B", "D.mkv F.mkv")] // another programme
    [InlineData("VF", "VF, VOA HD, VA", "F.deu.default.mka F.mkv")] // the better one is too large, the other one steps in
    public async Task LaterLanguages_ShouldGoByTheNameOfTheVideo(string first, string later, string expected)
    {
        // Act
        foreach (var run in first.Split('|').Append(later))
        {
            await RunAsync(run, _subscription);
        }

        // Assert
        Assert.Equal(expected, GetFiles());
        Assert.Empty(await RunAsync(later, _subscription));
    }

    [Fact]
    public async Task LaterLanguages_ShouldGoByTheirOwnTitle_WhenTheVideoIsGone()
    {
        // Arrange
        await RunAsync("VF", _subscription);
        Directory.Delete(Path.Combine(_database.Folder.FullName, FrenchName), recursive: true);

        // Act
        await RunAsync("VA", _subscription);

        // Assert
        Assert.Equal("D.mkv", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldNotGoByTheVideo_OfAnotherSubscription()
    {
        // Arrange
        await RunAsync("VF", _subscription);

        // Act
        await RunAsync("VA", _subscription with { Id = Guid.NewGuid() });

        // Assert
        Assert.Equal("D.mkv F.mkv", GetFiles());
    }

    [Theory]
    [InlineData(true, "F.fra.mkv F.mkv F.spa.mkv")]
    [InlineData(false, "F.fra.mkv F.mkv F.spa.mka")] // switched off by now
    public async Task LaterLanguages_ShouldGoByTheName_ThatHasALanguage(bool isStillOn, string expected)
    {
        // Arrange: whole videos for all languages
        var subscription = _subscription with { Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } };
        await RunAsync("VF", subscription);
        _notes.Clear();

        // Act
        await RunAsync("VF, VA, VE[ESP]", isStillOn ? subscription : _subscription);

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldNotGoByAVideo_ThatCouldBeInAnyLanguage()
    {
        // Arrange: earlier versions of the plugin did not leave a note, and the name does not say it either
        await RunAsync("VF", _subscription);
        _notes.Clear();

        // Act
        await RunAsync("VF, VA", _subscription);

        // Assert: the German version must not count as downloaded
        Assert.Equal("D.mkv F.mkv", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldNotGoByAVideo_ThatCouldBeInAnyLanguage_NextToAnother()
    {
        // Arrange: whole videos of an earlier version of the plugin, the French one was taken for German
        await AddAsync(Path.Combine(FrenchName, FrenchName + ".und.mkv"), "und", null);
        await AddAsync(Path.Combine(FrenchName, FrenchName + ".mkv"), "deu", null);
        _notes.Clear();

        // Act
        await RunAsync("VF, VA", _subscription with { Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } });

        // Assert
        Assert.Contains("D.mkv", GetFiles(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LaterLanguages_ShouldGoByAnotherVideo_WhenTheMainOneIsGone()
    {
        // Arrange: two cuts, and the user deleted the French one
        await RunAsync("VF", _subscription);
        await RunAsync("VF, VA 100", _subscription);
        File.Delete(Path.Combine(_database.Folder.FullName, FrenchName, FrenchName + ".mkv"));

        // Act
        await RunAsync("VF, VA 100, VE[ESP] 100", _subscription);

        // Assert: Jellyfin only finds a soundtrack that begins with the name of a video
        Assert.Equal("F.deu.mkv F.deu.spa.mka", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldNotTakeAFrenchVideoForGerman_WhenOnlyTheSoundIsMissing()
    {
        // Arrange: whole videos, switched off by now. Without a note, only the name tells that it is French
        var download = new DownloadSettings { SelectedAudioLanguages = ["fra", "und"] };
        await RunAsync("VF", _subscription with { Download = download with { DownloadFullVideoForSecondaryAudio = true } });
        _notes.Clear();

        // Act
        await RunAsync("VF, VOA", _subscription with { Download = download });

        // Assert: it is downloaded, as it was before
        Assert.Equal("D.deu.mka F.fra.mkv", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldWait_WhenTheVideoCannotBeRead()
    {
        // Arrange
        await RunAsync("VF", _subscription);
        _isUnreadable = true;

        // Act
        await RunAsync("VF, VA", _subscription);

        // Assert
        Assert.Equal("F.mkv", GetFiles());
    }

    [Theory]
    [InlineData(FrenchName + " [DGS].mkv", null)]
    [InlineData(FrenchName + " [AD].fra.mkv", null)]
    [InlineData(FrenchName + " [KS].mkv", null)]
    [InlineData(FrenchName + ".mkv", true)] // the user renamed it
    [InlineData(FrenchName + ".mp4", null)] // from elsewhere, found in the library
    [InlineData(FrenchName + "?.mkv", null)]
    public async Task LaterLanguages_ShouldNotGoByFiles_ThatAreNoMainVideo(string name, bool? hasSignLanguage)
    {
        // Arrange
        await AddAsync(Path.Combine(FrenchName, name), "fra", hasSignLanguage);

        // Act
        await RunAsync("VA", _subscription);

        // Assert
        Assert.Contains("D.mkv", GetFiles(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LaterLanguages_ShouldGoByTheMainVideo_NextToOthers()
    {
        // Arrange
        await RunAsync("VF", _subscription);
        await AddAsync(Path.Combine(FrenchName, FrenchName + " [DGS].mkv"), "fra", null);

        // Act
        await RunAsync("VF, VA", _subscription);

        // Assert
        Assert.Equal("F [DGS].mkv F.deu.default.mka F.mkv", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldAlwaysGoByTheSameVideo()
    {
        // Arrange: two old titles. A file that is there gets a new date in the history
        await AddAsync(Path.Combine(FrenchName, FrenchName + ".mkv"), "fra", null);
        await AddAsync(Path.Combine("Un canard", "Un canard.mkv"), "fra", null);

        // Act
        for (var run = 0; run < 3; run++)
        {
            await RunAsync("VF, VA", _subscription with { IgnoreHistory = true });
        }

        // Assert
        Assert.Equal("F.mkv Un canard.deu.default.mka Un canard.mkv", GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldWait_WhenTheirSoundtrackCannotBeRead()
    {
        // Arrange
        var subscription = _subscription with { IgnoreHistory = true };
        await RunAsync("VF, VE[ESP]", subscription);
        _readerMock
            .Setup(x => x.TryReadAsync(It.Is<string?>(path => path!.EndsWith(".spa.mka", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddedMetadata(null, IsUnreadable: true));

        // Act
        await RunAsync("VF, VE[ESP] 100", subscription);

        // Assert: not the whole video once more
        Assert.Equal("F.mkv F.spa.mka", GetFiles());
    }

    [Theory]
    [InlineData(false, "F.deu.mkv F.mkv F.spa.mka")]
    [InlineData(true, "F.fra.mkv F.mkv F.spa.mkv")] // whole videos have their language in the name
    public async Task LaterLanguages_ShouldNotComeAgain_WhenArteNamesAnotherLength(bool wantsWholeVideos, string expected)
    {
        // Arrange
        var subscription = _subscription with { IgnoreHistory = true };
        await RunAsync("VF, VE[ESP]", subscription with { Download = subscription.Download with { DownloadFullVideoForSecondaryAudio = wantsWholeVideos } });

        // Act: the German page has a cut of its own, and its length counts for all other languages
        await RunAsync("VF, VA 100, VE[ESP] 100", subscription with { Download = subscription.Download with { DownloadFullVideoForSecondaryAudio = wantsWholeVideos } });

        // Assert
        Assert.Equal(expected, GetFiles());
    }

    [Fact]
    public async Task LaterLanguages_ShouldGoByTheTitleOfToday_WhenOnlyAnotherLanguageHasIt()
    {
        // Arrange: whole videos, and the original was saved under another title
        var subscription = _subscription with { IgnoreHistory = true, Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true } };
        await AddAsync(Path.Combine(GermanName, GermanName + ".fra.mkv"), "fra", null);
        await AddAsync(Path.Combine("Un", "Un.und.mkv"), "und", null);

        // Act
        await RunAsync("VF, VA", subscription);

        // Assert
        Assert.Equal("D.fra.mkv D.mkv Un.und.mkv", GetFiles());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaterLanguages_ShouldGoByTheTitleOfToday_WhenThereAreTwoVideos(bool hasNote)
    {
        // Arrange: that is how earlier versions of the plugin left them
        await RunAsync("VF", _subscription);
        await AddAsync(Path.Combine(GermanName, GermanName + ".mkv"), "deu", null);
        if (!hasNote)
        {
            _notes.Remove(Path.Combine(_database.Folder.FullName, GermanName, GermanName + ".mkv"));
        }

        // Act
        await RunAsync("VF, VA, VE[ESP]", _subscription with { IgnoreHistory = true });

        // Assert
        Assert.Equal("D.fra.mka D.mkv D.spa.mka F.mkv", GetFiles());
    }

    private async Task AddAsync(string name, string language, bool? hasSignLanguage)
    {
        var path = Path.Combine(_database.Folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty);
        _notes[path] = new MediaMetadata { Language = language, DurationSeconds = 3000 };
        await _history.AddAsync(new HistoryEpisode
        {
            SubscriptionId = _subscription.Id,
            GroupKey = "129848-012-A",
            GroupKeyOrigin = GroupKeyOrigin.Arte,
            Versions = [new HistoryVersion { ItemId = name, Language = language, HasSignLanguage = hasSignLanguage, Files = [new HistoryFile { Path = path, Type = FileType.Video, CreatedAt = DateTime.UtcNow }] }],
        });
    }

    private string GetFiles() => string.Join(' ', _database.Folder.GetFiles("*.mk?", SearchOption.AllDirectories)
        .Select(file => file.Directory!.Name switch
        {
            FrenchName => "F" + file.Name[FrenchName.Length..],
            GermanName => "D" + file.Name[GermanName.Length..],
            _ => file.Name,
        })
        .Order(StringComparer.Ordinal));

    // Finds and saves what is listed: arte's code, 100 if it is longer, B for another programme, HD for a video that is too large.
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
        var configuration = new PluginConfiguration { Paths = { DefaultDownloadPath = _database.Folder.FullName } };
        var parser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        var processor = SubscriptionProcessorFactory.Create(
            apiClientMock.Object,
            parser,
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            new LocalMediaScanner(Mock.Of<ILogger<LocalMediaScanner>>(), parser),
            history: _history,
            queue: queueMock.Object,
            metadataReader: _readerMock.Object);

        await processor.ProcessSubscriptionAsync(subscription, CancellationToken.None);

        foreach (var job in jobs)
        {
            // A file that is there is not downloaded again.
            foreach (var path in job.DownloadItems.Select(item => item.DestinationPath).Where(path => !subscription.IgnoreHistory || !File.Exists(path)))
            {
                Assert.False(File.Exists(path), path);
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
        var (code, programme) = (parts[0], parts.Contains("B") ? "129848-099-A" : "129848-012-A");
        var isGermanPage = code is "VA" or "VAAUD" or "VOA";
        return new ResultItemDto
        {
            Id = code + programme,
            Channel = "ARTE",
            Topic = isGermanPage ? "Kultur" : "Culture",
            Title = (parts.Contains("interview") ? "Interview mit der Ente" : (isGermanPage ? GermanName : FrenchName)) + (parts.Contains("part") ? " - Folge 5 (1)" : string.Empty) + (code.EndsWith("AUD", StringComparison.Ordinal) ? " (Audiodeskription)" : string.Empty),
            Description = string.Empty,
            Duration = TimeSpan.FromSeconds(parts.Contains("100") ? 3100 : 3000),
            WebsiteUrl = $"https://www.arte.tv/{(isGermanPage ? "de" : "fr")}/videos/{programme}/{(isGermanPage ? "die-ente" : "le-chant-du-canard")}/",
            VideoUrls = [new VideoUrlDto { Url = $"https://manifest-arte.akamaized.net/Generate/b4e381c5/{code}-ST{(isGermanPage ? "A" : "F")}/{programme}.m3u8", Quality = parts.Contains("HD") ? 3 : 2 }],
            SubtitleUrls = [],
            ExternalIds = [],
        };
    }
}
