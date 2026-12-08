using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class MediathekSubtitleProviderTests : IDisposable
{
    private const string VttUrl = "https://api.ardmediathek.de/player-service/subtitle/webvtt/urn:ard:subtitle:abc.vtt";
    private const string TtmlUrl = "https://api.ardmediathek.de/player-service/subtitle/ebutt/urn:ard:subtitle:abc";

    private readonly Mock<IMediathekMetadataResolver> _resolverMock;
    private readonly Mock<HttpMessageHandler> _httpHandlerMock;
    private readonly MediathekSubtitleProvider _provider;

    public MediathekSubtitleProviderTests()
    {
        _resolverMock = new Mock<IMediathekMetadataResolver>();
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<MediathekItemMetadata>());

        _httpHandlerMock = new Mock<HttpMessageHandler>();
        var httpClientFactoryMock = new Mock<IHttpClientFactory>();
        httpClientFactoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_httpHandlerMock.Object));

        _provider = new MediathekSubtitleProvider(
            _resolverMock.Object,
            httpClientFactoryMock.Object,
            new Mock<ILogger<MediathekSubtitleProvider>>().Object);
    }

    public void Dispose()
    {
        _provider.Dispose();
    }

    private static MediathekItemMetadata Metadata(
        string? id = "id-1",
        MediathekMetadataSource source = MediathekMetadataSource.ApiById,
        int minutes = 90,
        params SubtitleUrlDto[] subtitles)
    {
        return new MediathekItemMetadata
        {
            Id = id,
            Name = "Zerrissen",
            OriginalTitle = "Folge 5: Zerrissen",
            Topic = "Tatort",
            Channel = "ARD",
            Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
            Duration = TimeSpan.FromMinutes(minutes),
            SubtitleUrls = subtitles,
            Source = source,
        };
    }

    private static SubtitleUrlDto Vtt(string url = VttUrl) => new() { Url = url, Type = SubtitleType.WEBVTT };

    private static SubtitleUrlDto Ttml(string url = TtmlUrl) => new() { Url = url, Type = SubtitleType.TTML };

    private static SubtitleSearchRequest Request(bool isPerfectMatch = false, string language = "ger", long? runtimeTicks = null)
    {
        return new SubtitleSearchRequest
        {
            Language = language,
            TwoLetterISOLanguageName = language == "ger" ? "de" : "en",
            ContentType = VideoContentType.Episode,
            MediaPath = "/media/Tatort/Staffel 2/S02E05 - Zerrissen.mkv",
            Name = "Zerrissen",
            SeriesName = "Tatort",
            ParentIndexNumber = 2,
            IndexNumber = 5,
            IsPerfectMatch = isPerfectMatch,
            RuntimeTicks = runtimeTicks,
        };
    }

    private void SetupExactMatch(MediathekItemMetadata? metadata)
    {
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.Is<MediathekItemLookup>(l => !l.AllowSearch && l.Path != null), It.IsAny<CancellationToken>()))
            .ReturnsAsync(metadata);
    }

    private void SetupHttpResponse(string content, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        _httpHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(statusCode) { Content = new StringContent(content, Encoding.UTF8) });
    }

    [Fact]
    public void Properties_ShouldDescribeProvider()
    {
        // Arrange
        // Act
        var name = _provider.Name;
        var types = _provider.SupportedMediaTypes.ToList();

        // Assert
        Assert.Equal(MediathekProviderConstants.ProviderName, name);
        Assert.Contains(VideoContentType.Episode, types);
        Assert.Contains(VideoContentType.Movie, types);
    }

    [Fact]
    public async Task Search_ShouldReturnExactMatch_WhenResolverFindsEntryWithWebVtt()
    {
        // Arrange
        SetupExactMatch(Metadata(subtitles: [Ttml(), Vtt()]));

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsHashMatch);
        Assert.Equal("vtt", result.Format);
        Assert.Equal("ger", result.ThreeLetterISOLanguageName);
        Assert.Equal(MediathekProviderConstants.ProviderName, result.ProviderName);
        Assert.Equal("Tatort - Folge 5: Zerrissen", result.Name);
        Assert.Equal("ARD", result.Author);
        Assert.False(string.IsNullOrWhiteSpace(result.Id));
        _resolverMock.Verify(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldPassRequestDataToResolver()
    {
        // Arrange
        MediathekItemLookup? captured = null;
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .Callback<MediathekItemLookup, CancellationToken>((l, _) => captured = l)
            .ReturnsAsync((MediathekItemMetadata?)null);
        var request = Request();
        request.ProviderIds[MediathekProviderConstants.IdKey] = "nfo-id";

        // Act
        await _provider.Search(request, CancellationToken.None);

        // Assert
        Assert.NotNull(captured);
        Assert.False(captured.AllowSearch);
        Assert.True(captured.IsEpisode);
        Assert.Equal(request.MediaPath, captured.Path);
        Assert.Equal("Zerrissen", captured.Name);
        Assert.Equal("Tatort", captured.SeriesTopic);
        Assert.Equal(2, captured.SeasonNumber);
        Assert.Equal(5, captured.EpisodeNumber);
        Assert.Equal("nfo-id", captured.ProviderIds[MediathekProviderConstants.IdKey]);
    }

    [Fact]
    public async Task Search_ShouldReturnEmpty_WhenLanguageIsNotGerman()
    {
        // Arrange
        SetupExactMatch(Metadata(subtitles: [Vtt()]));

        // Act
        var results = await _provider.Search(Request(language: "eng"), CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _resolverMock.Verify(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldReturnEmpty_WhenExactMatchOnlyHasTtml()
    {
        // Arrange
        SetupExactMatch(Metadata(subtitles: [Ttml()]));

        // Act
        var results = await _provider.Search(Request(), CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldLookUpEntryById_WhenEmbeddedMetadataHasNoSubtitle()
    {
        // Arrange
        SetupExactMatch(Metadata(id: "embedded-id", source: MediathekMetadataSource.Embedded));
        _resolverMock
            .Setup(r => r.ResolveItemAsync(
                It.Is<MediathekItemLookup>(l => l.Path == null && l.ProviderIds[MediathekProviderConstants.IdKey] == "embedded-id"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Metadata(id: "embedded-id", subtitles: [Vtt()]));

        // Act
        var results = (await _provider.Search(Request(), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsHashMatch);
    }

    [Fact]
    public async Task Search_ShouldNotSearch_WhenPerfectMatchIsRequiredAndNoExactMatchExists()
    {
        // Arrange
        SetupExactMatch(null);

        // Act
        var results = await _provider.Search(Request(isPerfectMatch: true), CancellationToken.None);

        // Assert
        Assert.Empty(results);
        _resolverMock.Verify(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Search_ShouldReturnFuzzyMatches_WhenNoExactMatchExists()
    {
        // Arrange
        SetupExactMatch(null);
        const string otherVtt = "https://example.org/other.vtt";
        _resolverMock
            .Setup(r => r.SearchItemsAsync(It.Is<MediathekItemLookup>(l => l.AllowSearch), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                Metadata(id: "a", subtitles: [Vtt()]),
                Metadata(id: "b", subtitles: [Ttml()]), // no WebVTT
                Metadata(id: "c", minutes: 30, subtitles: [Vtt(otherVtt)]), // runtime does not match
                Metadata(id: "d", subtitles: [Vtt()]), // duplicate subtitle url
            });

        // Act
        var results = (await _provider.Search(Request(runtimeTicks: TimeSpan.FromMinutes(88).Ticks), CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.False(result.IsHashMatch);
        Assert.Equal("vtt", result.Format);
    }

    [Fact]
    public async Task GetSubtitles_ShouldReturnWebVttStream_WhenIdComesFromSearch()
    {
        // Arrange
        SetupExactMatch(Metadata(subtitles: [Vtt()]));
        SetupHttpResponse("WEBVTT\n\n00:00:01.000 --> 00:00:02.000\nHallo");
        var searchResult = (await _provider.Search(Request(), CancellationToken.None)).Single();

        // Act
        var response = await _provider.GetSubtitles(searchResult.Id, CancellationToken.None);

        // Assert
        Assert.Equal("vtt", response.Format);
        Assert.Equal("ger", response.Language);
        Assert.False(response.IsForced);
        using var reader = new StreamReader(response.Stream);
        Assert.StartsWith("WEBVTT", await reader.ReadToEndAsync(), StringComparison.Ordinal);
        _httpHandlerMock.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(m => m.RequestUri!.ToString() == VttUrl),
            ItExpr.IsAny<CancellationToken>());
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

    [Fact]
    public async Task GetSubtitles_ShouldThrow_WhenContentIsNotWebVtt()
    {
        // Arrange
        SetupExactMatch(Metadata(subtitles: [Vtt()]));
        SetupHttpResponse("<?xml version=\"1.0\"?><tt></tt>");
        var searchResult = (await _provider.Search(Request(), CancellationToken.None)).Single();

        // Act
        var act = () => _provider.GetSubtitles(searchResult.Id, CancellationToken.None);

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(act);
    }

    [Theory]
    [InlineData("WEBVTT\n", true)]
    [InlineData("﻿WEBVTT\n", true)]
    [InlineData("  \r\nWEBVTT", true)]
    [InlineData("<tt></tt>", false)]
    [InlineData("", false)]
    public void IsWebVtt_ShouldDetectSignature(string content, bool expected)
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes(content);

        // Act
        var result = MediathekSubtitleProvider.IsWebVtt(bytes);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(90, 90, true)]
    [InlineData(90, 82, true)] // within 10 %
    [InlineData(90, 75, false)]
    [InlineData(10, 11.5, true)] // within the 2 minute minimum tolerance
    [InlineData(10, 13, false)]
    public void IsRuntimeMatch_ShouldCompareWithTolerance(double runtimeMinutes, double durationMinutes, bool expected)
    {
        // Arrange
        var runtimeTicks = TimeSpan.FromMinutes(runtimeMinutes).Ticks;
        var duration = TimeSpan.FromMinutes(durationMinutes);

        // Act
        var result = MediathekSubtitleProvider.IsRuntimeMatch(runtimeTicks, duration);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsRuntimeMatch_ShouldReturnTrue_WhenRuntimeIsUnknown()
    {
        // Arrange
        long? runtimeTicks = null;

        // Act
        var result = MediathekSubtitleProvider.IsRuntimeMatch(runtimeTicks, TimeSpan.FromMinutes(90));

        // Assert
        Assert.True(result);
    }
}
