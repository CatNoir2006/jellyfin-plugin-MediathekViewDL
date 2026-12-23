using System.Net;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadSizeEstimatorTests
{
    private const string VideoUrl = "https://pdvideosdaserste.de/video.mp4";
    private const string StreamUrl = "https://arte.tv/video.m3u8";

    private readonly Mock<HttpMessageHandler> _handlerMock = new();
    private readonly DownloadSizeEstimator _estimator;

    public DownloadSizeEstimatorTests()
    {
        _estimator = new DownloadSizeEstimator(new HttpClient(_handlerMock.Object), Mock.Of<ILogger<DownloadSizeEstimator>>());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, 1234L, 1234L)]
    [InlineData(HttpStatusCode.OK, null, null)] // the server does not say
    [InlineData(HttpStatusCode.OK, 0L, null)]
    [InlineData(HttpStatusCode.NotFound, 99L, null)] // the size of the error page
    public async Task EstimateAsync_ShouldAskTheServer_ForAFile(HttpStatusCode status, long? length, long? expected)
    {
        // Arrange
        Answer(() =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentLength = length;
            return new HttpResponseMessage(status) { Content = length is null ? new StreamContent(new UnknownLengthStream()) : content };
        });

        // Act
        var size = await _estimator.EstimateAsync(VideoUrl, null, CancellationToken.None);

        // Assert: without downloading it
        Assert.Equal(expected, size);
        _handlerMock.Protected().Verify("SendAsync", Times.Once(), ItExpr.Is<HttpRequestMessage>(r => r.Method == HttpMethod.Head), ItExpr.IsAny<CancellationToken>());
    }

    [Theory]
    [InlineData("BANDWIDTH=8000000,AVERAGE-BANDWIDTH=4000000,RESOLUTION=1920x1080", 60, 30_000_000L)] // arte
    [InlineData("AVERAGE-BANDWIDTH=4000000,BANDWIDTH=8000000", 60, 30_000_000L)]
    [InlineData("BANDWIDTH=4164000,CODECS=\"avc1.77.31,mp4a.40.2\",RESOLUTION=1280x720", 82, 42_681_000L)] // ORF, really 46.5 MB
    [InlineData("RESOLUTION=1280x720", 60, null)]
    [InlineData("BANDWIDTH=8000000", 0, null)] // duration unknown
    [InlineData("BANDWIDTH=8000000", null, null)]
    public async Task EstimateAsync_ShouldUseTheDataRate_ForAStream(string attributes, int? seconds, long? expected)
    {
        // Arrange: ffmpeg takes the best variant, wherever it is listed
        Answer(() => Playlist($"#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=500000\nlow.m3u8\n#EXT-X-STREAM-INF:{attributes}\nhigh.m3u8\n#EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=99000000,URI=\"i.m3u8\"\n"
            .Replace("BANDWIDTH=500000\n", attributes.Contains("BANDWIDTH", StringComparison.Ordinal) ? "BANDWIDTH=500000\n" : "RESOLUTION=1x1\n", StringComparison.Ordinal)));

        // Act
        var size = await _estimator.EstimateAsync(StreamUrl, seconds is null ? null : TimeSpan.FromSeconds(seconds.Value), CancellationToken.None);

        // Assert
        Assert.Equal(expected, size);
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXTINF:6.0,\nseg1.ts\n#EXT-X-ENDLIST\n")] // SRF and WDR: no variants, no data rate
    [InlineData("<html>")]
    public async Task EstimateAsync_ShouldKnowNothing_WithoutADataRate(string content)
    {
        // Arrange
        Answer(() => Playlist(content));

        // Act
        var size = await _estimator.EstimateAsync(StreamUrl, TimeSpan.FromMinutes(1), CancellationToken.None);

        // Assert
        Assert.Null(size);
    }

    [Theory]
    [InlineData(VideoUrl)]
    [InlineData(StreamUrl)]
    public async Task EstimateAsync_ShouldKnowNothing_WhenTheServerDoesNotAnswer(string url)
    {
        // Arrange
        Answer(() => throw new HttpRequestException("offline"));

        // Act
        var size = await _estimator.EstimateAsync(url, TimeSpan.FromMinutes(1), CancellationToken.None);

        // Assert
        Assert.Null(size);
    }

    [Fact]
    public async Task EstimateAsync_ShouldStop_WhenTheDownloadIsCancelled()
    {
        // Arrange
        Answer(() => throw new OperationCanceledException());

        // Act
        var act = () => _estimator.EstimateAsync(VideoUrl, null, new CancellationToken(true));

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }

    private static HttpResponseMessage Playlist(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private void Answer(Func<HttpResponseMessage> response) => _handlerMock
        .Protected()
        .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
        .Returns(() => Task.Run(response));

    private sealed class UnknownLengthStream : MemoryStream
    {
        public override bool CanSeek => false;
    }
}
