using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class MediathekMetadataResolverTests : IDisposable
{
    private readonly Mock<IMediathekViewApiClient> _apiClientMock;
    private readonly Mock<IDownloadHistoryRepository> _historyMock;
    private readonly Mock<IEmbeddedMetadataReader> _embeddedReaderMock;
    private readonly MediathekMetadataResolver _resolver;

    public MediathekMetadataResolverTests()
    {
        _apiClientMock = new Mock<IMediathekViewApiClient>();
        _historyMock = new Mock<IDownloadHistoryRepository>();
        _embeddedReaderMock = new Mock<IEmbeddedMetadataReader>();
        var videoParser = new VideoParser(new Mock<ILogger<VideoParser>>().Object, new LanguageDetectionService());

        _historyMock.Setup(h => h.GetItemIdsByDirectoryAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync([]);
        _apiClientMock
            .Setup(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { Groups = [], QueryInfo = new QueryInfoDto() });

        _resolver = new MediathekMetadataResolver(
            _apiClientMock.Object,
            _historyMock.Object,
            _embeddedReaderMock.Object,
            videoParser,
            new Mock<ILogger<MediathekMetadataResolver>>().Object);
    }

    public void Dispose()
    {
        _resolver.Dispose();
    }

    private static ResultItemDto Item(string title, string topic = "Tatort", string id = "id", string channel = "ARD", int minutes = 90)
    {
        return new ResultItemDto
        {
            Id = id,
            Title = title,
            Topic = topic,
            Channel = channel,
            Description = "Beschreibung von " + title,
            Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
            Duration = TimeSpan.FromMinutes(minutes),
            WebsiteUrl = "https://www.ardmediathek.de/video/" + id,
            VideoUrls = new List<VideoUrlDto>(),
            SubtitleUrls = new List<SubtitleUrlDto>(),
            ExternalIds = new List<ExternalId>(),
        };
    }

    private void SetupSearchResults(params ResultItemDto[] items)
    {
        _apiClientMock
            .Setup(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { Groups = items.Select(ResultGroupDto.FromSingleVersion).ToList(), QueryInfo = new QueryInfoDto() });
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldUseTheDownloadedVersion_WhenTheGroupHasSeveral()
    {
        // Arrange
        const string path = "/media/Tatort/Staffel 2/S02E05 - Zerrissen [AD].mkv";
        _historyMock.Setup(h => h.GetItemIdByPathAsync(path)).ReturnsAsync("ad-id");
        _apiClientMock
            .Setup(a => a.GetEntryByIdAsync("ad-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResultGroupDto { Versions = [Item("Zerrissen (S02/E05)", id: "main-id"), Item("Zerrissen (S02/E05) (Audiodeskription)", id: "ad-id")] });

        // Act
        var result = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = path, IsEpisode = true }, CancellationToken.None);

        // Assert
        Assert.Equal("ad-id", result?.Id);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldUseIdFromDownloadHistory_WhenPathIsKnown()
    {
        // Arrange
        const string path = "/media/Tatort/Staffel 2/S02E05 - Zerrissen.mkv";
        _historyMock.Setup(h => h.GetItemIdByPathAsync(path)).ReturnsAsync("hist-id");
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("hist-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Folge 5: Zerrissen (S02/E05)", id: "hist-id")));

        // Act
        var result = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = path, IsEpisode = true }, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(MediathekMetadataSource.ApiById, result!.Source);
        Assert.Equal("hist-id", result.Id);
        Assert.Equal("Zerrissen", result.Name);
        Assert.Equal(2, result.SeasonNumber);
        Assert.Equal(5, result.EpisodeNumber);
        Assert.Equal("ARD", result.Channel);
        Assert.Equal("https://www.ardmediathek.de/video/hist-id", result.WebsiteUrl);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldUseProviderId_WhenHistoryHasNoEntry()
    {
        // Arrange
        var lookup = new MediathekItemLookup
        {
            Path = "/media/film.mkv",
            ProviderIds = new Dictionary<string, string> { [MediathekProviderConstants.IdKey] = "nfo-id" },
        };
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("nfo-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Der Film", topic: "Filme im Ersten", id: "nfo-id")));

        // Act
        var result = await _resolver.ResolveItemAsync(lookup, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("nfo-id", result!.Id);
        Assert.Equal("Der Film", result.Name);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldIncludeSubtitleUrls_WhenResolvedViaApi()
    {
        // Arrange
        const string path = "/media/Tatort/S02E05 - Zerrissen.mkv";
        var subtitles = new List<SubtitleUrlDto>
        {
            new() { Url = "https://example.org/sub.xml", Type = SubtitleType.TTML },
            new() { Url = "https://example.org/sub.vtt", Type = SubtitleType.WEBVTT },
        };
        _historyMock.Setup(h => h.GetItemIdByPathAsync(path)).ReturnsAsync("hist-id");
        _apiClientMock
            .Setup(a => a.GetEntryByIdAsync("hist-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Folge 5: Zerrissen (S02/E05)", id: "hist-id") with { SubtitleUrls = subtitles }));

        // Act
        var result = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = path, IsEpisode = true }, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(subtitles, result.SubtitleUrls);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldFallBackToEmbeddedMetadata_WhenApiNoLongerKnowsTheEntry()
    {
        // Arrange
        const string path = "/media/Tatort/S02E05 - Zerrissen.strm";
        _historyMock.Setup(h => h.GetItemIdByPathAsync(path)).ReturnsAsync("expired");
        _apiClientMock.Setup(a => a.GetEntryByIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((ResultGroupDto?)null);
        _embeddedReaderMock.Setup(r => r.ReadAsync(path, It.IsAny<CancellationToken>())).ReturnsAsync(new MediaMetadata
        {
            Id = "expired",
            OriginalTitle = "Folge 5: Zerrissen (S02/E05)",
            OriginalTopic = "Tatort",
            Description = "Eingebettet",
            SeasonNumber = 2,
            EpisodeNumber = 5,
            Channel = "ARD",
            Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
            DurationSeconds = 5400,
        });

        // Act
        var result = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = path, IsEpisode = true }, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(MediathekMetadataSource.Embedded, result!.Source);
        Assert.Equal("Zerrissen", result.Name);
        Assert.Equal("Eingebettet", result.Description);
        Assert.Equal(TimeSpan.FromSeconds(5400), result.Duration);
        Assert.Equal(2, result.SeasonNumber);
        _apiClientMock.Verify(a => a.GetEntryByIdAsync("expired", It.IsAny<CancellationToken>()), Times.Once);
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("file-id", null)]
    [InlineData("another-id", null)] // found again in the library by a subscription
    [InlineData(null, null)] // the subscription was deleted
    [InlineData(null, "file-id")]
    [InlineData(null, " file-id ")]
    [InlineData(null, " ")]
    public async Task ResolveItemAsync_ShouldUseTheStoredResult_WithoutReadingTheTitleAgain(string? historyId, string? providerId)
    {
        // Arrange: the original title alone would be S02E05 "Zerrissen"
        SetupStoredResult(historyId, StoredResult());

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup(providerId), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal((MediathekMetadataSource.Embedded, "file-id", "Zerrissen - 2024-01-21"), (result.Source, result.Id, result.Name));
        Assert.Equal((3, 7, 27), (result.SeasonNumber, result.EpisodeNumber, result.AbsoluteEpisodeNumber));
        Assert.Equal(("Folge 5: Zerrissen (S02/E05)", "Tatort", "ARD", "Eingebettet"), (result.OriginalTitle, result.Topic, result.Channel, result.Description));
        Assert.Equal((new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero), TimeSpan.FromMinutes(90)), (result.Timestamp, result.Duration));
        _apiClientMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldNotFindNumbers_TheDownloadDidNotFind()
    {
        // Arrange
        var metadata = StoredResult();
        metadata.SeasonNumber = metadata.EpisodeNumber = metadata.AbsoluteEpisodeNumber = null;
        SetupStoredResult("file-id", metadata);

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup(providerId: null), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal((null, null, null), (result.SeasonNumber, result.EpisodeNumber, result.AbsoluteEpisodeNumber));
    }

    [Theory]
    [InlineData(null, "chosen-id", "chosen-id", "chosen-id")]
    [InlineData(null, "FILE-ID", "FILE-ID", "FILE-ID")] // IDs are case-sensitive
    [InlineData("file-id", "chosen-id", "chosen-id", "chosen-id")] // the item in the history has expired
    [InlineData("file-id", "chosen-id", "file-id chosen-id", "file-id")]
    [InlineData("another-id", "chosen-id", "another-id chosen-id", "file-id")] // the file was replaced
    [InlineData("another-id", "another-id", "another-id", "file-id")]
    [InlineData(null, "chosen-id", "", "file-id")] // nobody knows the chosen item
    [InlineData("file-id", "chosen-id", "", "file-id")]
    public async Task ResolveItemAsync_ShouldUseTheItemTheUserAssigned_IfTheHistoryDoesNotKnowBetter(string? historyId, string providerId, string available, string expectedId)
    {
        // Arrange
        SetupStoredResult(historyId, StoredResult());
        foreach (var id in available.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            _apiClientMock.Setup(a => a.GetEntryByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Der Film", id: id)));
        }

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup(providerId), CancellationToken.None);

        // Assert
        Assert.Equal((expectedId, expectedId == "file-id" ? "Zerrissen - 2024-01-21" : "Der Film"), (result?.Id, result?.Name));
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldUseTheStoredResult_WhenTheHistoryCannotBeRead()
    {
        // Arrange
        SetupStoredResult(historyId: null, StoredResult());
        _historyMock.Setup(h => h.GetItemIdByPathAsync(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("database is locked"));

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup(providerId: null), CancellationToken.None);

        // Assert
        Assert.Equal("file-id", result?.Id);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldKeepTheStoredResult_WithoutABroadcastDate()
    {
        // Arrange: files of older versions are completed by the API in this case
        var metadata = StoredResult();
        metadata.Timestamp = null;
        SetupStoredResult(historyId: null, metadata);
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("file-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Der Film", id: "file-id")));

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup("chosen-id"), CancellationToken.None);

        // Assert
        Assert.Equal("Zerrissen - 2024-01-21", result?.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task ResolveItemAsync_ShouldReadTheTitle_OfFilesFromOlderVersions(string? storedTitle)
    {
        // Arrange
        var metadata = StoredResult();
        metadata.Title = storedTitle;
        SetupStoredResult("file-id", metadata);
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("file-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Folge 5: Zerrissen (S02/E05)", id: "file-id")));

        // Act
        var result = await _resolver.ResolveItemAsync(CreateLookup(providerId: null), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal((MediathekMetadataSource.ApiById, "Zerrissen", 2, 5), (result.Source, result.Name, result.SeasonNumber, result.EpisodeNumber));
    }

    private static MediathekItemLookup CreateLookup(string? providerId) => new()
    {
        Path = "/media/Tatort/Zerrissen.mkv",
        IsEpisode = true,
        ProviderIds = providerId is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [MediathekProviderConstants.IdKey] = providerId },
    };

    private static MediaMetadata StoredResult() => new()
    {
        Id = "file-id",
        Title = "Zerrissen - 2024-01-21",
        SeasonNumber = 3,
        EpisodeNumber = 7,
        AbsoluteEpisodeNumber = 27,
        Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
        DurationSeconds = 5400,
        OriginalTitle = "Folge 5: Zerrissen (S02/E05)",
        OriginalTopic = "Tatort",
        Channel = "ARD",
        Description = "Eingebettet",
    };

    private void SetupStoredResult(string? historyId, MediaMetadata metadata)
    {
        const string path = "/media/Tatort/Zerrissen.mkv";
        _embeddedReaderMock.Setup(r => r.ReadAsync(path, It.IsAny<CancellationToken>())).ReturnsAsync(metadata);
        _historyMock.Setup(h => h.GetItemIdByPathAsync(path)).ReturnsAsync(historyId);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldCompleteOldEmbeddedMetadataViaApi_WhenTimestampIsMissing()
    {
        // Arrange
        const string path = "/media/Tatort/S02E05 - Zerrissen.mkv";
        _embeddedReaderMock.Setup(r => r.ReadAsync(path, It.IsAny<CancellationToken>())).ReturnsAsync(new MediaMetadata
        {
            Id = "old-id",
            OriginalTitle = "Zerrissen",
            OriginalTopic = "Tatort",
        });
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("old-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Zerrissen", id: "old-id")));

        // Act
        var result = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = path, IsEpisode = true }, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(MediathekMetadataSource.ApiById, result!.Source);
        Assert.Equal("ARD", result.Channel);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldNotSearch_WhenSearchIsNotAllowed()
    {
        // Arrange
        var lookup = new MediathekItemLookup { Name = "Der Film", AllowSearch = false };
        SetupSearchResults(Item("Der Film"));

        // Act
        var result = await _resolver.ResolveItemAsync(lookup, CancellationToken.None);

        // Assert
        Assert.Null(result);
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveItemAsync_ShouldContinue_WhenApiThrows()
    {
        // Arrange
        var lookup = new MediathekItemLookup
        {
            Path = "/media/film.mkv",
            ProviderIds = new Dictionary<string, string> { [MediathekProviderConstants.IdKey] = "nfo-id" },
            AllowSearch = false,
        };
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("nfo-id", It.IsAny<CancellationToken>())).ThrowsAsync(new MediathekConnectionException("offline"));
        _embeddedReaderMock.Setup(r => r.ReadAsync("/media/film.mkv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaMetadata { Id = "nfo-id", OriginalTitle = "Der Film", Timestamp = DateTimeOffset.UnixEpoch });

        // Act
        var result = await _resolver.ResolveItemAsync(lookup, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(MediathekMetadataSource.Embedded, result!.Source);
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldMatchEpisodeBySeasonAndEpisode()
    {
        // Arrange
        SetupSearchResults(
            Item("Folge 4: Anderer Fall (S02/E04)", id: "e4"),
            Item("Folge 5: Zerrissen (S02/E05)", id: "e5"),
            Item("XL-Trailer: Zerrissen", id: "trailer", minutes: 2));
        var lookup = new MediathekItemLookup
        {
            Name = "S02E05 - Zerrissen",
            SeasonNumber = 2,
            EpisodeNumber = 5,
            IsEpisode = true,
            SeriesTopic = "Tatort",
        };

        // Act
        var results = await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        var result = Assert.Single(results);
        Assert.Equal("e5", result.Id);
        Assert.Equal(MediathekMetadataSource.Search, result.Source);
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldSendTopicAndTitleQueries()
    {
        // Arrange
        var calls = new List<ApiQueryDto>();
        _apiClientMock
            .Setup(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .Callback((ApiQueryDto q, CancellationToken _) => calls.Add(q))
            .ReturnsAsync(new QueryResultDto { Groups = [], QueryInfo = new QueryInfoDto() });
        var lookup = new MediathekItemLookup { Name = "S02E05 - Zerrissen", IsEpisode = true, SeriesTopic = "Tatort" };

        // Act
        await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        var first = calls.First();
        Assert.Equal(2, first.Queries.Count);
        Assert.Contains(first.Queries, q => q.Fields.Contains(QueryFieldType.Topic) && q.Query == "Tatort");
        Assert.Contains(first.Queries, q => q.Fields.Contains(QueryFieldType.Title) && q.Query == "Zerrissen");
        Assert.Equal(50, first.Size);
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldRetryWithTopicOnly_WhenTitleQueryFindsNothing()
    {
        // Arrange
        var calls = new List<ApiQueryDto>();
        _apiClientMock
            .Setup(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .Callback((ApiQueryDto q, CancellationToken _) => calls.Add(q))
            .ReturnsAsync((ApiQueryDto q, CancellationToken _) => new QueryResultDto
            {
                Groups = q.Queries.Count == 1 ? [ResultGroupDto.FromSingleVersion(Item("Ganz anderer Titel (S02/E05)", id: "e5"))] : [],
                QueryInfo = new QueryInfoDto(),
            });
        var lookup = new MediathekItemLookup { Name = "S02E05 - Zerissen", SeasonNumber = 2, EpisodeNumber = 5, IsEpisode = true, SeriesTopic = "Tatort" };

        // Act
        var results = await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        Assert.Equal(2, calls.Count);
        Assert.Equal("e5", Assert.Single(results).Id);
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldReturnEmpty_WhenEpisodeHasNoTopic()
    {
        // Arrange
        var lookup = new MediathekItemLookup { Name = "S02E05 - Zerrissen", IsEpisode = true };

        // Act
        var results = await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldPreferVariantWithoutAudioDescription_ForMovies()
    {
        // Arrange
        SetupSearchResults(
            Item("Der Film - Hörfassung", topic: "Filme im Ersten", id: "ad"),
            Item("Der Film", topic: "Filme im Ersten", id: "normal"),
            Item("Ein völlig anderer Film", topic: "Filme im Ersten", id: "other"));
        var lookup = new MediathekItemLookup { Name = "Der Film", IsEpisode = false };

        // Act
        var results = await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        Assert.Equal(new[] { "normal", "ad" }, results.Select(r => r.Id).ToArray());
    }

    [Fact]
    public async Task SearchItemsAsync_ShouldCacheIdenticalSearches()
    {
        // Arrange
        SetupSearchResults(Item("Der Film", id: "normal"));
        var lookup = new MediathekItemLookup { Name = "Der Film" };

        // Act
        await _resolver.SearchItemsAsync(lookup, CancellationToken.None);
        await _resolver.SearchItemsAsync(lookup, CancellationToken.None);

        // Assert
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResolveSeriesAsync_ShouldUseDownloadHistoryOfSeriesFolder()
    {
        // Arrange
        _historyMock.Setup(h => h.GetItemIdsByDirectoryAsync("/media/Mein Tatort", It.IsAny<int>()))
            .ReturnsAsync(["hist-id"]);
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("hist-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Item("Zerrissen", topic: "Tatort", channel: "ARD", id: "hist-id")));

        // Act
        var result = await _resolver.ResolveSeriesAsync("Mein Tatort", "/media/Mein Tatort", new Dictionary<string, string>(), true, CancellationToken.None);

        // Assert
        Assert.Equal(new MediathekSeriesMetadata("Tatort", "ARD"), result);
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveSeriesAsync_ShouldUseEmbeddedMetadataOfFilesInSeriesFolder()
    {
        // Arrange
        var dir = Path.Combine(Path.GetTempPath(), "mvdl-series-" + Guid.NewGuid().ToString("N"));
        var seasonDir = Path.Combine(dir, "Staffel 1");
        Directory.CreateDirectory(seasonDir);
        var file = Path.Combine(seasonDir, "S01E01 - Pilot.strm");
        await File.WriteAllTextAsync(file, "https://example.com/video.mp4");
        _embeddedReaderMock.Setup(r => r.ReadAsync(file, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaMetadata { OriginalTopic = "Die Serie", OriginalTitle = "Pilot", Channel = "ZDF" });

        try
        {
            // Act
            var result = await _resolver.ResolveSeriesAsync("Ordnername", dir, new Dictionary<string, string>(), true, CancellationToken.None);

            // Assert
            Assert.Equal(new MediathekSeriesMetadata("Die Serie", "ZDF"), result);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ResolvePagesAsync_ShouldPreferTheNewestEpisodes_ToExtras()
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("mvdl-pages");
        try
        {
            var season = folder.CreateSubdirectory("Staffel 3");
            var files = Enumerable.Range(1, 6).Select(number => Path.Combine(season.FullName, $"S03E0{number}.strm"))
                .Concat(Enumerable.Range(1, 6).Select(number => Path.Combine(season.CreateSubdirectory("trailers").FullName, $"Trailer {number}.strm")))
                .ToList();
            files.ForEach(file => File.WriteAllText(file, string.Empty));
            _embeddedReaderMock.Setup(r => r.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string? file, CancellationToken _) => new MediaMetadata { Id = "id", Title = "Titel", OriginalTitle = "Titel", OriginalTopic = "Thema", WebsiteUrl = Path.GetFileNameWithoutExtension(file) });

            // Act
            var pages = await _resolver.ResolvePagesAsync(folder.FullName, CancellationToken.None);

            // Assert
            Assert.Equal(["S03E06", "S03E05", "S03E04", "S03E03", "S03E02"], pages);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ResolveSeriesAsync_ShouldSearchTopic_AndPickMostFrequentChannel()
    {
        // Arrange
        SetupSearchResults(
            Item("A", topic: "Tatort", channel: "ARD"),
            Item("B", topic: "Tatort", channel: "ARD"),
            Item("C", topic: "Tatort", channel: "ORF"),
            Item("D", topic: "Tatort - Die Doku", channel: "SWR"));

        // Act
        var result = await _resolver.ResolveSeriesAsync("tatort", null, new Dictionary<string, string>(), true, CancellationToken.None);

        // Assert
        Assert.Equal(new MediathekSeriesMetadata("Tatort", "ARD"), result);
    }

    [Fact]
    public async Task ResolveSeriesAsync_ShouldNotSearch_WhenSearchIsNotAllowedAndNoTopicIsStored()
    {
        // Arrange
        SetupSearchResults(Item("A", topic: "Tatort"));

        // Act
        var result = await _resolver.ResolveSeriesAsync("Tatort", null, new Dictionary<string, string>(), false, CancellationToken.None);

        // Assert
        Assert.Null(result);
        _apiClientMock.Verify(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("/media/Tatort/Staffel 2/S02E05 - Zerrissen.mkv", "Tatort")]
    [InlineData("/media/Tatort/S02E05 - Zerrissen.mkv", "Tatort")]
    [InlineData("/media/Tatort/Staffel 1/trailers/Trailer.mkv", "Tatort")]
    [InlineData(null, null)]
    public void GetSeriesFolderName_ShouldSkipSeasonAndExtraFolders(string? path, string? expected)
    {
        // Arrange
        // (path is provided by the test data)

        // Act
        var result = MediathekMetadataResolver.GetSeriesFolderName(path);

        // Assert
        Assert.Equal(expected, result);
    }
}
