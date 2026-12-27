using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class FileDownloaderTests : IDisposable
{
    private const string TestUrl = "https://ard.de/video.mp4";
    private readonly Mock<ILogger<FileDownloader>> _loggerMock;
    private readonly Mock<IHttpClientFactory> _httpClientFactoryMock;
    private readonly Mock<HttpMessageHandler> _httpMessageHandlerMock;
    private readonly Mock<IConfigurationProvider> _configProviderMock;
    private readonly FileDownloader _downloader;
    private readonly string _tempDir;

    public FileDownloaderTests()
    {
        _loggerMock = new Mock<ILogger<FileDownloader>>();
        _httpClientFactoryMock = new Mock<IHttpClientFactory>();
        _httpMessageHandlerMock = new Mock<HttpMessageHandler>();
        _configProviderMock = new Mock<IConfigurationProvider>();

        var config = new PluginConfiguration
        {
            Maintenance = new Configuration.Groups.MaintenanceOptions { AllowDownloadOnUnknownDiskSpace = true }
        };
        _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);

        var client = new HttpClient(_httpMessageHandlerMock.Object);
        _httpClientFactoryMock.Setup(x => x.CreateClient(FileDownloader.HttpClientName)).Returns(client);

        var appPathsMock = new Mock<IServerApplicationPaths>();
        appPathsMock.SetupGet(p => p.TempDirectory).Returns(Path.GetTempPath());
        _downloader = new FileDownloader(_loggerMock.Object, _httpClientFactoryMock.Object, _configProviderMock.Object, appPathsMock.Object);
        _tempDir = Path.Combine(Path.GetTempPath(), $"MediathekViewDL_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); }
            catch { /* cleanup best-effort */ }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Film.mkv")]
    [InlineData("Serie/Staffel 1")]
    [InlineData("Serie/Staffel 1/S01E01.mkv")]
    public void GetDiskSpace_ShouldFindTheDrive_HoweverManyFoldersAreMissing(string path)
    {
        // Act
        var space = FileDownloader.GetDiskSpace(Path.Combine(_tempDir, path));

        // Assert
        Assert.NotNull(space);
        Assert.True(space > 0);
    }

    private void SetupHttpResponse(HttpStatusCode statusCode, byte[]? content = null)
    {
        var stream = content != null ? new MemoryStream(content) : Stream.Null;
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StreamContent(stream)
        };

        _httpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(r => r.RequestUri == new Uri(TestUrl)),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);
    }

    [Fact]
    public async Task DownloadFileAsync_SuccessfulDownload_ReturnsTrueAndCreatesFile()
    {
        // Arrange
        var content = "test file content"u8.ToArray();
        var path = Path.Combine(_tempDir, "video.mp4");
        SetupHttpResponse(HttpStatusCode.OK, content);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.True(result);
        Assert.True(File.Exists(path));
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task DownloadFileAsync_NotFound_ReturnsFalse()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mp4");
        SetupHttpResponse(HttpStatusCode.NotFound);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task DownloadFileAsync_Forbidden_ReturnsFalse()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mp4");
        SetupHttpResponse(HttpStatusCode.Forbidden);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task DownloadFileAsync_ServerError_ReturnsFalse()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mp4");
        SetupHttpResponse(HttpStatusCode.InternalServerError);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task DownloadFileAsync_EmptyUrl_ReturnsFalse()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mp4");

        // Act
        var result = await _downloader.DownloadFileAsync(string.Empty, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task DownloadFileAsync_NullConfig_ReturnsFalse()
    {
        // Arrange
        _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns((PluginConfiguration?)null);
        var path = Path.Combine(_tempDir, "video.mp4");

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task DownloadFileAsync_DisallowedDomain_ReturnsFalse()
    {
        // Arrange
        var config = new PluginConfiguration
        {
            Network = new Configuration.Groups.NetworkOptions { AllowUnknownDomains = false }
        };
        _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
        var path = Path.Combine(_tempDir, "video.mp4");

        // Act
        var result = await _downloader.DownloadFileAsync("https://malicious-site.com/video.mp4", path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task DownloadFileAsync_HttpRequestException_ReturnsFalse()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.mp4");

        _httpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task GenerateStreamingUrlFileAsync_SuccessfulCreation_ReturnsTrueAndCreatesFile()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.strm");

        // Act
        var result = await _downloader.GenerateStreamingUrlFileAsync(TestUrl, path, CancellationToken.None);

        // Assert
        Assert.True(result);
        Assert.True(File.Exists(path));
        Assert.Equal(TestUrl, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task GenerateStreamingUrlFileAsync_WithMetadata_AppendsCommentAfterUrl()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.strm");
        var metadata = new MediaMetadata
        {
            Id = "abc",
            DownloadUrl = TestUrl,
            VideoUrls = [TestUrl],
            OriginalTitle = "Test Title",
            Description = "Test Description",
        };

        // Act
        var result = await _downloader.GenerateStreamingUrlFileAsync(TestUrl, path, CancellationToken.None, metadata);

        // Assert
        Assert.True(result);
        Assert.True(File.Exists(path));
        var lines = await File.ReadAllLinesAsync(path);
        Assert.Equal(2, lines.Length);
        Assert.Equal(TestUrl, lines[0]);
        Assert.StartsWith(MediaMetadataKeys.StrmCommentPrefix, lines[1]);
        Assert.Contains("\"id\":\"abc\"", lines[1]);
        Assert.Contains("\"downloadUrl\":\"" + TestUrl + "\"", lines[1]);
    }

    [Fact]
    public async Task GenerateStreamingUrlFileAsync_WithNullMetadata_DoesNotAddComment()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "video.strm");

        // Act
        var result = await _downloader.GenerateStreamingUrlFileAsync(TestUrl, path, CancellationToken.None, null);

        // Assert
        Assert.True(result);
        var content = await File.ReadAllTextAsync(path);
        Assert.Equal(TestUrl, content);
    }

    [Fact]
    public async Task DownloadFileAsync_ShouldFailAndLeaveNoFile_WhenTheServerClosesEarly()
    {
        // Arrange - 17 bytes arrive, 117 were announced.
        var content = "test file content"u8.ToArray();
        var path = Path.Combine(_tempDir, "subtitle.vtt");
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(content)) };
        response.Content.Headers.ContentLength = content.Length + 100;
        _httpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.Is<HttpRequestMessage>(r => r.RequestUri == new Uri(TestUrl)), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert - nothing a later run would skip as "already there".
        Assert.False(result);
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public async Task DownloadFileAsync_ShouldFailAndLeaveNoFile_WhenTheConnectionDropsMidway()
    {
        // Arrange - the body stream breaks off after the first bytes.
        var path = Path.Combine(_tempDir, "subtitle.vtt");
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BreakingStream("WEBVTT\n\n00:00"u8.ToArray())) };
        _httpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.Is<HttpRequestMessage>(r => r.RequestUri == new Uri(TestUrl)), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);

        // Act
        var result = await _downloader.DownloadFileAsync(TestUrl, path, null, CancellationToken.None);

        // Assert
        Assert.False(result);
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public async Task DownloadFileAsync_ShouldFailAndLeaveNoFile_WhenTheServerStopsSending()
    {
        // Arrange
        var config = new PluginConfiguration { Maintenance = new Configuration.Groups.MaintenanceOptions { AllowDownloadOnUnknownDiskSpace = true } };
        var downloader = new FileDownloader(_loggerMock.Object, _httpClientFactoryMock.Object, Mock.Of<IConfigurationProvider>(provider => provider.ConfigurationOrNull == config), Mock.Of<IServerApplicationPaths>())
        {
            ReadTimeout = TimeSpan.FromMilliseconds(100),
        };
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BreakingStream("WEBVTT\n\n00:00"u8.ToArray(), isSilent: true)) };
        _httpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.Is<HttpRequestMessage>(r => r.RequestUri == new Uri(TestUrl)), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(response);

        // Act
        var result = await downloader.DownloadFileAsync(TestUrl, Path.Combine(_tempDir, "subtitle.vtt"), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        Assert.False(result);
        Assert.Empty(Directory.GetFiles(_tempDir));
    }

    /// <summary>
    /// A response body that delivers some bytes and then fails like a dropped connection, or never sends anything again.
    /// </summary>
    private sealed class BreakingStream(byte[] firstBytes, bool isSilent = false) : MemoryStream(firstBytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            return read > 0 ? read : throw new IOException("Connection reset by peer");
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = base.Read(buffer.Span);
            if (read == 0 && isSilent)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return read > 0 ? read : throw new IOException("Connection reset by peer");
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
