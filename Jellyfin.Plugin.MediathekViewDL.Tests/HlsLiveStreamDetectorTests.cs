using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class HlsLiveStreamDetectorTests
{
    private const string MasterUrl = "https://wdr-event.ard-mcdn.de/wdr/event12/hls/de/master1080p5000.m3u8";
    private const string VariantUrl = "https://wdr-event.ard-mcdn.de/wdr/event12/hls/de/1080p5000/index.m3u8";

    private const string MasterPlaylist =
        "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1920x1080\n1080p5000/index.m3u8\n";

    private const string LiveMediaPlaylist =
        "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:1234\n#EXTINF:6.0,\nseg1234.ts\n#EXTINF:6.0,\nseg1235.ts\n";

    private const string RecordedMediaPlaylist =
        "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6.0,\nseg1.ts\n#EXTINF:6.0,\nseg2.ts\n#EXT-X-ENDLIST\n";

    private readonly Dictionary<string, HttpResponseMessage> _responses = new(StringComparer.Ordinal);
    private readonly List<string> _requestedUrls = new();
    private readonly HlsLiveStreamDetector _detector;

    public HlsLiveStreamDetectorTests()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                var url = req.RequestUri!.AbsoluteUri;
                _requestedUrls.Add(url);
                return Task.FromResult(_responses.TryGetValue(url, out var response)
                    ? response
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            });

        _detector = new HlsLiveStreamDetector(new HttpClient(handlerMock.Object), Mock.Of<ILogger<HlsLiveStreamDetector>>());
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportLive_WhenTheMasterPlaylistsVariantHasNoEnd()
    {
        // Arrange: the shape of the real event stream that blocked the download queue.
        Serve(MasterUrl, MasterPlaylist);
        Serve(VariantUrl, LiveMediaPlaylist);

        // Act
        var isLive = await _detector.IsLiveStreamAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.True(isLive);
        Assert.Equal(new[] { MasterUrl, VariantUrl }, _requestedUrls);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportRecording_WhenTheMasterPlaylistsVariantHasAnEnd()
    {
        // Arrange
        Serve(MasterUrl, MasterPlaylist);
        Serve(VariantUrl, RecordedMediaPlaylist);

        // Act
        var isLive = await _detector.IsLiveStreamAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.False(isLive);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportLive_WhenAMediaPlaylistHasNoEnd()
    {
        // Arrange
        Serve(VariantUrl, LiveMediaPlaylist);

        // Act
        var isLive = await _detector.IsLiveStreamAsync(VariantUrl, CancellationToken.None);

        // Assert
        Assert.True(isLive);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportRecording_WhenTheMediaPlaylistDeclaresItselfVod()
    {
        // Arrange
        Serve(VariantUrl, "#EXTM3U\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:6.0,\nseg1.ts\n");

        // Act
        var isLive = await _detector.IsLiveStreamAsync(VariantUrl, CancellationToken.None);

        // Assert
        Assert.False(isLive);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldNotRequestAnything_WhenTheUrlIsNotAnHlsPlaylist()
    {
        // Arrange
        const string Mp4Url = "https://rodlzdf-a.akamaihd.net/de/zdf/film_6660k_p37v17.mp4";

        // Act
        var isLive = await _detector.IsLiveStreamAsync(Mp4Url, CancellationToken.None);

        // Assert
        Assert.False(isLive);
        Assert.Empty(_requestedUrls);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportRecording_WhenThePlaylistCannotBeRead()
    {
        // Arrange: nothing served, so every request answers 404. A failed check must never stop a
        // download that would otherwise work.

        // Act
        var isLive = await _detector.IsLiveStreamAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.False(isLive);
    }

    [Fact]
    public async Task IsLiveStreamAsync_ShouldReportRecording_WhenTheResponseIsNotAPlaylist()
    {
        // Arrange
        Serve(MasterUrl, "<html>Access denied</html>");

        // Act
        var isLive = await _detector.IsLiveStreamAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.False(isLive);
    }

    private void Serve(string url, string content)
    {
        _responses[url] = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
    }
}
