using System.Net;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Every request to a broadcaster carries the configured user agent. Uses the real registration of the clients.
/// </summary>
public sealed class UserAgentTests : IDisposable
{
    private const string Url = "https://ard.de/video.m3u8";

    private readonly PluginConfiguration _configuration = new() { Network = { AllowUnknownDomains = true, UserAgent = "Plugin/1 (Test)" } };
    private readonly RecordingHandler _server = new();
    private readonly ServiceProvider _services;

    public UserAgentTests()
    {
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(() => _configuration);
        configurationMock.Setup(x => x.Configuration).Returns(() => _configuration);

        // "echo" instead of ffmpeg: the output is the arguments.
        var encoderMock = new Mock<IMediaEncoder>();
        encoderMock.Setup(x => x.EncoderPath).Returns("echo");
        encoderMock.Setup(x => x.ProbePath).Returns("echo");

        var services = new ServiceCollection();
        services.AddLogging();
        new ServiceRegistrator().RegisterServices(services, Mock.Of<IServerApplicationHost>());
        services.AddSingleton(configurationMock.Object);
        services.AddSingleton(encoderMock.Object);
        services.ConfigureAll<HttpClientFactoryOptions>(options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = _server));
        _services = services.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    [Theory]
    [InlineData("Plugin/1 (Test)", "Plugin/1 (Test)")]
    [InlineData(" (odd; value ", "(odd; value")]
    [InlineData("", NetworkOptions.DefaultUserAgent)]
    [InlineData("  ", NetworkOptions.DefaultUserAgent)]
    [InlineData(null, NetworkOptions.DefaultUserAgent)]
    public async Task UrlValidation_ShouldSendTheUserAgent(string? configured, string expected)
    {
        // Arrange
        _configuration.Network.UserAgent = configured!;

        // Act
        await _services.GetRequiredService<IUrlValidationService>().ValidateUrlAsync(Url, CancellationToken.None);

        // Assert
        Assert.Equal([expected], _server.UserAgents);
    }

    [Fact]
    public async Task LiveStreamDetector_ShouldSendTheUserAgent()
    {
        // Act
        await _services.GetRequiredService<IHlsLiveStreamDetector>().IsLiveStreamAsync(Url, CancellationToken.None);

        // Assert
        Assert.Equal(["Plugin/1 (Test)"], _server.UserAgents);
    }

    [Fact]
    public async Task HttpClient_ShouldUseAChangedSettingAtOnce_AndNotAddASecondUserAgent()
    {
        // Arrange
        var client = _services.GetRequiredService<IHttpClientFactory>().CreateClient(FileDownloader.HttpClientName);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Other/1");

        // Act
        await client.GetAsync(Url);
        _configuration.Network.UserAgent = "New/2";
        await client.GetAsync(Url);

        // Assert
        Assert.Equal(["Plugin/1 (Test)", "New/2"], _server.UserAgents);
    }

    [Fact]
    public async Task OtherClients_ShouldKeepTheirUserAgent()
    {
        // Act: these belong to Jellyfin and other plugins, too
        await _services.GetRequiredService<IHttpClientFactory>().CreateClient().GetAsync(Url);

        // Assert
        Assert.Equal([string.Empty], _server.UserAgents);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FFmpeg_ShouldSendTheUserAgent(bool useProbe)
    {
        // Arrange
        string[] args = useProbe ? [Url] : ["-i", Url, "out.mkv"];

        // Act
        var result = await _services.GetRequiredService<IFFmpegService>().ExecuteFFmpegAsync(args, CancellationToken.None, useProbe);

        // Assert
        Assert.Contains("-user_agent Plugin/1 (Test) ", result.Output, StringComparison.Ordinal);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // As it is sent, not split into its parts.
            UserAgents.Add(request.Headers.NonValidated.TryGetValues("User-Agent", out var value) ? value.ToString() : string.Empty);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("#EXTM3U\n#EXT-X-ENDLIST\n") });
        }
    }
}
