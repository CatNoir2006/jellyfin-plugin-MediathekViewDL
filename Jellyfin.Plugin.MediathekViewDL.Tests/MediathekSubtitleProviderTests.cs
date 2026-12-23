using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class MediathekSubtitleProviderTests : IDisposable
{
    private const string MediaPath = "/media/Tatort/Staffel 2/S02E05 - Zerrissen.mkv";
    private const string VttUrl = "https://example.org/sub.vtt";
    private const string TtmlUrl = "https://example.org/sub.xml";

    private readonly Mock<IDownloadHistoryRepository> _historyMock;
    private readonly Mock<IEmbeddedMetadataReader> _embeddedReaderMock;
    private readonly Mock<IMediathekViewApiClient> _apiClientMock;
    private readonly Mock<IMediathekMetadataResolver> _resolverMock;
    private readonly Mock<HttpMessageHandler> _httpHandlerMock;
    private readonly MediathekSubtitleProvider _provider;

    public MediathekSubtitleProviderTests()
    {
        _historyMock = new Mock<IDownloadHistoryRepository>();
        _embeddedReaderMock = new Mock<IEmbeddedMetadataReader>();
        _apiClientMock = new Mock<IMediathekViewApiClient>();
        _resolverMock = new Mock<IMediathekMetadataResolver>();
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<MediathekItemMetadata>());

        _httpHandlerMock = new Mock<HttpMessageHandler>();
        var httpClientFactoryMock = new Mock<IHttpClientFactory>();
        httpClientFactoryMock.Setup(f => f.CreateClient(FileDownloader.HttpClientName)).Returns(() => new HttpClient(_httpHandlerMock.Object));

        _provider = new MediathekSubtitleProvider(
            _historyMock.Object,
            _embeddedReaderMock.Object,
            _apiClientMock.Object,
            _resolverMock.Object,
            new Mock<ILibraryManager>().Object,
            httpClientFactoryMock.Object,
            new Mock<ILogger<MediathekSubtitleProvider>>().Object);
    }

    public void Dispose()
    {
        _provider.Dispose();
    }

    private static SubtitleUrlDto Vtt(string url = VttUrl) => new() { Url = url, Type = SubtitleType.WEBVTT };

    private static SubtitleUrlDto Ttml(string url = TtmlUrl) => new() { Url = url, Type = SubtitleType.TTML };

    private static ResultItemDto Entry(string id, params SubtitleUrlDto[] subtitles)
    {
        return new ResultItemDto
        {
            Id = id,
            Title = "Folge 5: Zerrissen",
            Topic = "Tatort",
            Channel = "ARD",
            Description = string.Empty,
            VideoUrls = new List<VideoUrlDto>(),
            SubtitleUrls = subtitles,
            ExternalIds = new List<ExternalId>(),
        };
    }

    private static MediathekItemMetadata SearchResult(string id, params SubtitleUrlDto[] subtitles)
    {
        return new MediathekItemMetadata { Id = id, Name = "Zerrissen", OriginalTitle = "Folge 5: Zerrissen", Topic = "Tatort", SubtitleUrls = subtitles };
    }

    private static SubtitleSearchRequest Request(bool isPerfectMatch = false, string language = "ger")
    {
        return new SubtitleSearchRequest
        {
            Language = language,
            TwoLetterISOLanguageName = language == "ger" ? "de" : "en",
            ContentType = VideoContentType.Episode,
            MediaPath = MediaPath,
            Name = "Zerrissen",
            SeriesName = "Tatort",
            ParentIndexNumber = 2,
            IndexNumber = 5,
            IsPerfectMatch = isPerfectMatch,
        };
    }

    private void SetupHistoryId(string id)
    {
        _historyMock.Setup(h => h.GetByDownloadPathAsync(MediaPath)).ReturnsAsync(new DownloadHistoryEntry { ItemId = id, DownloadPath = MediaPath });
    }

    private void SetupEmbedded(string? id, string? subtitleUrl, string title = "Folge 5: Zerrissen", string topic = "Tatort")
    {
        _embeddedReaderMock
            .Setup(r => r.ReadAsync(MediaPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaMetadata { Id = id ?? string.Empty, SubtitleUrl = subtitleUrl, OriginalTitle = title, OriginalTopic = topic });
    }

    [Fact]
    public async Task Search_ShouldUseSubtitleFromApi_WhenIdIsInHistory()
    {
        // Arrange
        SetupHistoryId("hist-id");
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("hist-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Entry("hist-id", Ttml(), Vtt())));

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsHashMatch);
        Assert.Equal("vtt", result.Format);
        Assert.Equal("ger", result.ThreeLetterISOLanguageName);
        Assert.Equal("Tatort - Folge 5: Zerrissen", result.Name);
        Assert.Equal(MediathekProviderConstants.ProviderName, result.ProviderName);
        _embeddedReaderMock.Verify(r => r.ReadAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldNotOfferForeignSubtitlesAsGerman()
    {
        // Arrange: the French version of an arte programme
        const string FrenchUrl = "https://arte-cmafhls.akamaized.net/medias/129848-012-A_st_VF-FRA_44083265_8016580.vtt";
        SetupHistoryId("hist-id");
        SetupEmbedded("hist-id", FrenchUrl);
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("hist-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Entry("hist-id", Vtt(FrenchUrl))));

        // Act
        var results = await _provider.Search(Request(isPerfectMatch: true), CancellationToken.None);

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public async Task Search_ShouldUseEmbeddedSubtitleUrl_WhenHistoryHasNoMatch()
    {
        // Arrange
        SetupEmbedded("emb-id", VttUrl);

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsHashMatch);
        _apiClientMock.Verify(a => a.GetEntryByIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldUseTheSubtitleOfTheDownloadedVersion_WhenTheGroupHasSeveral()
    {
        // Arrange: every subtitle address answers with its own address
        const string mainUrl = "https://example.org/main.vtt";
        const string clearLanguageUrl = "https://example.org/clear-language.vtt";
        SetupHistoryId("clear-id");
        _apiClientMock
            .Setup(a => a.GetEntryByIdAsync("clear-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResultGroupDto { Versions = [Entry("main-id", Vtt(mainUrl)), Entry("clear-id", Vtt(clearLanguageUrl))] });
        _httpHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.ToString()) });

        // Act
        var results = await _provider.Search(Request(), CancellationToken.None);

        // Assert
        var subtitle = await _provider.GetSubtitles(Assert.Single(results).Id, CancellationToken.None);
        using var reader = new StreamReader(subtitle.Stream);
        Assert.Equal(clearLanguageUrl, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Search_ShouldAskApiWithEmbeddedId_WhenEmbeddedSubtitleIsNoWebVtt()
    {
        // Arrange
        SetupEmbedded("emb-id", TtmlUrl);
        _apiClientMock.Setup(a => a.GetEntryByIdAsync("emb-id", It.IsAny<CancellationToken>())).ReturnsAsync(ResultGroupDto.FromSingleVersion(Entry("emb-id", Vtt())));

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsHashMatch);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldReturnPartialMatchesWithWebVtt_WhenNoIdIsKnown()
    {
        // Arrange
        MediathekItemLookup? lookup = null;
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .Callback<MediathekItemLookup, CancellationToken>((l, _) => lookup = l)
            .ReturnsAsync(new[]
            {
                SearchResult("a", Vtt()),
                SearchResult("b", Ttml()),
                SearchResult("c", Vtt("https://example.org/other.vtt")),
            });

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.False(r.IsHashMatch));
        Assert.NotNull(lookup);
        Assert.Equal("Zerrissen", lookup.Name);
        Assert.Equal("Tatort", lookup.SeriesTopic);
        Assert.Equal(2, lookup.SeasonNumber);
        Assert.Equal(5, lookup.EpisodeNumber);
        Assert.True(lookup.IsEpisode);
    }

    [Fact]
    public async Task Search_ShouldLeaveOutOtherCuts_AndOfferTheClosestLengthFirst()
    {
        // Arrange: the file runs 88:00; one hit is another cut (95 min), two are the same broadcast.
        MediathekItemMetadata Hit(string title, TimeSpan duration, string url) =>
            new() { Id = title, Name = title, OriginalTitle = title, Topic = "Tatort", Duration = duration, SubtitleUrls = [Vtt(url)] };
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                Hit("Fassung 95", TimeSpan.FromMinutes(95), "https://example.org/95.vtt"),
                Hit("Fassung 88:20", TimeSpan.FromSeconds(88 * 60 + 20), "https://example.org/8820.vtt"),
                Hit("Fassung 88:02", TimeSpan.FromSeconds(88 * 60 + 2), "https://example.org/8802.vtt"),
            });
        var request = Request();
        request.RuntimeTicks = TimeSpan.FromMinutes(88).Ticks;

        // Act
        var results = (await _provider.Search(request, CancellationToken.None)).ToList();

        // Assert
        Assert.Equal(new[] { "Tatort - Fassung 88:02", "Tatort - Fassung 88:20" }, results.Select(r => r.Name));
    }

    [Fact]
    public async Task Search_ShouldTryFolderNameAsTopic_WhenSeriesNameFindsNothing()
    {
        // Arrange
        var request = Request();
        request.SeriesName = "Tatort (1970)";
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.SeriesTopic == "Tatort"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { SearchResult("a", Vtt()) });

        // Act
        var results = (await _provider.Search(request, CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.False(result.IsHashMatch);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.SeriesTopic == "Tatort (1970)"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Search_ShouldSearchWithEmbeddedTitleAndTopicFirst_WhenEmbeddedMetadataExists()
    {
        // Arrange
        SetupEmbedded(null, null, "Folge 111: Waidgerecht (S07/E11)", "Hubert und Staller");
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.SeriesTopic == "Hubert und Staller"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { SearchResult("a", Vtt()) });

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.False(result.IsHashMatch);
        _resolverMock.Verify(
            r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.Name == "Folge 111: Waidgerecht (S07/E11)" && l.IsEpisode), It.IsAny<CancellationToken>()),
            Times.Once);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.Name == "Zerrissen"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldSearchWithJellyfinData_WhenEmbeddedSearchFindsNothing()
    {
        // Arrange
        SetupEmbedded(null, null, "Folge 111: Waidgerecht (S07/E11)", "Hubert und Staller");
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.Name == "Zerrissen" && l.SeriesTopic == "Tatort"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { SearchResult("a", Vtt()) });

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        Assert.Single(results);
        _resolverMock.Verify(
            r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.Name == "Folge 111: Waidgerecht (S07/E11)" && l.SeriesTopic == "Hubert und Staller"), It.IsAny<CancellationToken>()),
            Times.Once);
        _resolverMock.Verify(
            r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.Name == "Folge 111: Waidgerecht (S07/E11)" && l.SeriesTopic == null && !l.IsEpisode), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Search_ShouldSearchByTitleOnly_WhenTopicSearchesFindNothing()
    {
        // Arrange
        MediathekItemLookup? lookup = null;
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.SeriesTopic == null), It.IsAny<CancellationToken>()))
            .Callback<MediathekItemLookup, CancellationToken>((l, _) => lookup = l)
            .ReturnsAsync(new[] { SearchResult("a", Vtt()) });

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        Assert.Single(results);
        Assert.NotNull(lookup);
        Assert.Equal("Zerrissen", lookup.Name);
        Assert.False(lookup.IsEpisode);
        Assert.Equal(2, lookup.SeasonNumber);
        Assert.Equal(5, lookup.EpisodeNumber);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.SeriesTopic == "Tatort"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Search_ShouldNotSearch_WhenPerfectMatchIsRequired()
    {
        // Arrange
        var request = Request(isPerfectMatch: true);

        // Act
        var results = await _provider.Search(request, CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldReturnEmpty_WhenLanguageIsNotGerman()
    {
        // Arrange
        SetupHistoryId("hist-id");

        // Act
        var results = await _provider.Search(Request(language: "eng"), CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _historyMock.Verify(h => h.GetByDownloadPathAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GetSubtitles_ShouldDownloadUrl_WhenIdComesFromSearch()
    {
        // Arrange
        SetupEmbedded(null, VttUrl);
        _httpHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.Is<HttpRequestMessage>(m => m.RequestUri!.ToString() == VttUrl), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("WEBVTT\n") });
        var searchResult = (await _provider.Search(Request(), CancellationToken.None)).Single();

        // Act
        var response = await _provider.GetSubtitles(searchResult.Id, CancellationToken.None);

        // Assert
        Assert.Equal("vtt", response.Format);
        Assert.Equal("ger", response.Language);
        using var reader = new StreamReader(response.Stream);
        Assert.Equal("WEBVTT\n", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task GetSubtitles_ShouldThrow_WhenIdIsUnknown()
    {
        // Arrange
        const string id = "unknown";

        // Act
        var act = () => _provider.GetSubtitles(id, CancellationToken.None);

        // Assert
        await Assert.ThrowsAsync<ResourceNotFoundException>(act);
    }
}
