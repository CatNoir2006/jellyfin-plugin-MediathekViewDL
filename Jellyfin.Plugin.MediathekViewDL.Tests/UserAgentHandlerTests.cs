using System.Net;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class UserAgentHandlerTests : IDisposable
{
    private readonly PluginConfiguration _configuration = new();
    private readonly Mock<IConfigurationProvider> _configurationMock = new();
    private readonly Mock<ILogger<UserAgentHandler>> _loggerMock = new();
    private readonly HttpClient _client;

    public UserAgentHandlerTests()
    {
        _configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);
        _client = new HttpClient(new UserAgentHandler(_configurationMock.Object, _loggerMock.Object) { InnerHandler = new EchoHandler() });
    }

    public void Dispose() => _client.Dispose();

    [Theory]
    [InlineData("Müllers Jellyfin/1")]
    [InlineData("Jellyfin/1 \U0001F4FA")]
    [InlineData("Jellyfin/1\r\nX-Other: 1")]
    [InlineData("Jelly\tfin/1")]
    [InlineData("Jellyfin/1\u007F")]
    [InlineData("Jellyfin/1\" -i /etc/passwd \"")]
    [InlineData("Jellyfin/1\\")]
    [InlineData("Jelly\\fin/1")]
    public async Task SendAsync_ShouldSendTheDefault_WhenTheValueCannotBeSent(string configured)
    {
        // Arrange
        _configuration.Network.UserAgent = configured;
        const string Expected = NetworkOptions.DefaultUserAgent;

        // Act: two requests
        var first = await _client.GetStringAsync("https://ard.de");
        var second = await _client.GetStringAsync("https://ard.de");

        // Assert: ffmpeg gets the same, and the user learns about it once
        Assert.Equal((Expected, Expected, Expected), (first, second, UserAgentHandler.GetUserAgent(_configurationMock.Object)));
        VerifyWarnings(Times.Once());
    }

    [Theory]
    [InlineData("~!#$%&'()*+,-./:;<=>?@[]^_`{|} Jellyfin/1", "~!#$%&'()*+,-./:;<=>?@[]^_`{|} Jellyfin/1")]
    [InlineData("\n  Jellyfin/1\n", "Jellyfin/1")] // written like this in the file
    [InlineData("", NetworkOptions.DefaultUserAgent)]
    [InlineData(null, NetworkOptions.DefaultUserAgent)]
    public async Task SendAsync_ShouldNotWarn_WhenTheValueIsFineOrEmpty(string? configured, string expected)
    {
        // Arrange
        _configuration.Network.UserAgent = configured!;

        // Act
        var userAgent = await _client.GetStringAsync("https://ard.de");

        // Assert
        Assert.Equal(expected, userAgent);
        VerifyWarnings(Times.Never());
    }

    private void VerifyWarnings(Times times) => _loggerMock.Verify(
        x => x.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
        times);

    private sealed class EchoHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.Headers.NonValidated["User-Agent"].ToString()) });
    }
}
