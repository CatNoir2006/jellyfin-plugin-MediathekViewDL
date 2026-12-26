using System.Net;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Every request to a broadcaster carries the configured user agent. Uses the real registration of the clients.
/// </summary>
public sealed class UserAgentTests : IDisposable
{
    private const string Url = "https://sender.invalid/video.m3u8";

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

        // Only Jellyfin's own client reaches the server: a request on any other way fails.
        services.AddHttpClient(NamedClient.Default).ConfigurePrimaryHttpMessageHandler(() => _server);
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
    public async Task DownloadSizeEstimator_ShouldSendTheUserAgent()
    {
        // Act
        await _services.GetRequiredService<IDownloadSizeEstimator>().EstimateAsync(Url, TimeSpan.FromMinutes(1), CancellationToken.None);

        // Assert
        Assert.Equal(["Plugin/1 (Test)"], _server.UserAgents);
    }

    /// <summary>
    /// Finds new classes by itself. If this fails, add the class to the list in <see cref="ServiceRegistrator"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(TypedClients))]
    public async Task EveryTypedClient_ShouldSendTheUserAgent(string clientName)
    {
        // Act
        await _services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName).GetAsync(Url);

        // Assert
        Assert.Equal(["Plugin/1 (Test)"], _server.UserAgents);
    }

    /// <summary>
    /// If this fails, let the new class use <see cref="FileDownloader.HttpClientName"/> for requests to the
    /// broadcasters, test that, and add it here.
    /// </summary>
    [Fact]
    public void EveryClassThatCreatesItsOwnClient_ShouldBeKnown()
    {
        // Arrange
        string[] requestsToBroadcasters = [nameof(FileDownloader), nameof(MediathekImageProvider), nameof(MediathekSubtitleProvider), nameof(UrlValidationService)];
        string[] images = [nameof(MediathekEpisodeProvider), nameof(MediathekMovieProvider), nameof(MediathekSeriesProvider)];

        // Act
        var classes = GetClassesThatNeed(typeof(IHttpClientFactory));

        // Assert
        Assert.Equal(requestsToBroadcasters.Concat(images).Order(StringComparer.Ordinal), classes.Order(StringComparer.Ordinal));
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
        await _services.GetRequiredService<IHttpClientFactory>().CreateClient(NamedClient.Default).GetAsync(Url);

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

    public static TheoryData<string> TypedClients() => new(GetClassesThatNeed(typeof(HttpClient)).Select(name => "I" + name));

    private static IEnumerable<string> GetClassesThatNeed(Type service) => typeof(ServiceRegistrator).Assembly.GetTypes()
        .Where(type => type.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == service)))
        .Select(type => type.Name);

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
