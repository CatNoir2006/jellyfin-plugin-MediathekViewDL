using Jellyfin.Plugin.MediathekViewDL.Channels;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.MediaInfo;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class MediathekChannelTests : IDisposable
{
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Sport im Westen", IsEnabled = true, IsVirtual = true };
    private readonly PluginConfiguration _configuration = new();
    private readonly Mock<ISubscriptionProcessor> _processorMock = new();
    private readonly Mock<IMediaEncoder> _encoderMock = new();
    private readonly Mock<IUrlValidationService> _validationMock = new();
    private readonly MediathekChannel _channel;

    public MediathekChannelTests()
    {
        _configuration.Subscriptions.Add(_subscription);
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(_configuration);

        _channel = new MediathekChannel(
            Mock.Of<ILogger<MediathekChannel>>(),
            configurationMock.Object,
            _processorMock.Object,
            _encoderMock.Object,
            _validationMock.Object);
    }

    public void Dispose() => _channel.Dispose();

    [Theory]
    [InlineData(1800, 1800L)]
    [InlineData(0, null)] // livestream, MediathekView sends no duration
    public async Task RunTimeTicks_ShouldBeUnknown_WhenTheEntryHasNoDuration(int seconds, long? expectedSeconds)
    {
        // Arrange
        var item = CreateItem(TimeSpan.FromSeconds(seconds));
        SetPlan(item, new VideoInfo { Title = item.Title });
        _processorMock
            .Setup(x => x.GetStreamUrlAsync(_subscription, item, It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://example.org/live.m3u8");
        long? expectedTicks = expectedSeconds * TimeSpan.TicksPerSecond;

        // Act
        var query = new InternalChannelItemQuery { FolderId = "vsub:" + _subscription.Id.ToString("N") };
        var listed = Assert.Single((await _channel.GetChannelItems(query, CancellationToken.None)).Items);
        var mediaSource = Assert.Single(await _channel.GetChannelItemMediaInfo(listed.Id, CancellationToken.None));

        // Assert
        Assert.Equal(expectedTicks, listed.RunTimeTicks);
        Assert.Equal(expectedTicks, mediaSource.RunTimeTicks);
    }

    [Fact]
    public async Task GetChannelItemMediaInfo_ShouldPlayAnotherEntry_WhenTheFirstOneHasNoFittingVideo()
    {
        // Arrange
        var item = CreateItem(TimeSpan.FromMinutes(1));
        var plan = DownloadPlanner.CreatePlan(new VideoInfo { Title = item.Title }, PlanSettings.Of(_subscription));
        var others = new[] { item with { Id = "2" }, item with { Id = "3" }, item with { Id = "4" } };
        var version = new PlannedVersion(item, plan) { Alternatives = others.Select(other => new PlannedVersion(other, plan)).ToList() };
        _processorMock.Setup(x => x.GetChannelItemsAsync(_subscription, It.IsAny<CancellationToken>())).Returns(new[] { version }.ToAsyncEnumerable());
        _processorMock.Setup(x => x.GetStreamUrlAsync(_subscription, others[1], It.IsAny<CancellationToken>())).ReturnsAsync("https://example.org/3.m3u8");
        _processorMock.Setup(x => x.GetStreamUrlAsync(_subscription, others[2], It.IsAny<CancellationToken>())).ReturnsAsync("https://example.org/4.m3u8");

        // Act
        var query = new InternalChannelItemQuery { FolderId = "vsub:" + _subscription.Id.ToString("N") };
        var listed = Assert.Single((await _channel.GetChannelItems(query, CancellationToken.None)).Items);
        var mediaSource = Assert.Single(await _channel.GetChannelItemMediaInfo(listed.Id, CancellationToken.None));

        // Assert
        Assert.Equal("https://example.org/3.m3u8", mediaSource.Path);
    }

    [Theory]
    [InlineData(true, ChannelMediaContentType.Episode)]
    [InlineData(false, ChannelMediaContentType.Clip)]
    public async Task GetChannelItems_ShouldListThePlan(bool isShow, ChannelMediaContentType expectedType)
    {
        // Arrange
        SetPlan(CreateItem(TimeSpan.Zero), new VideoInfo { Title = "Gummersbach gegen Berlin", SeasonNumber = 2, EpisodeNumber = 5, IsShow = isShow, Language = "fra" });

        // Act
        var query = new InternalChannelItemQuery { FolderId = "vsub:" + _subscription.Id.ToString("N") };
        var listed = Assert.Single((await _channel.GetChannelItems(query, CancellationToken.None)).Items);

        // Assert
        Assert.Equal(("Gummersbach gegen Berlin (Französisch)", 2, 5, expectedType), (listed.Name, listed.ParentIndexNumber, listed.IndexNumber, listed.ContentType));
    }

    [Theory]
    [InlineData("Plugin/1 (Test)", "Plugin/1 (Test)")]
    [InlineData("", NetworkOptions.DefaultUserAgent)]
    public async Task GetChannelItemMediaInfo_ShouldRequireTheUserAgent(string configured, string expected)
    {
        // Arrange
        const string Url = "https://example.org/video.m3u8";
        _configuration.Network.UserAgent = configured;
        var item = CreateItem(TimeSpan.FromMinutes(1));
        SetPlan(item, new VideoInfo { Title = item.Title });
        _processorMock.Setup(x => x.GetStreamUrlAsync(_subscription, item, It.IsAny<CancellationToken>())).ReturnsAsync(Url);
        _validationMock.Setup(x => x.ValidateUrlAsync(Url, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        string? probedWith = null;
        _encoderMock
            .Setup(x => x.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .Callback((MediaInfoRequest request, CancellationToken _) => probedWith = request.MediaSource.RequiredHttpHeaders.GetValueOrDefault("User-Agent"))
            .ReturnsAsync(new MediaInfo());

        // Act
        var query = new InternalChannelItemQuery { FolderId = "vsub:" + _subscription.Id.ToString("N") };
        var listed = Assert.Single((await _channel.GetChannelItems(query, CancellationToken.None)).Items);
        var mediaSource = Assert.Single(await _channel.GetChannelItemMediaInfo(listed.Id, CancellationToken.None));

        // Assert: for probing and for playing
        Assert.Equal(expected, probedWith);
        Assert.Equal(expected, mediaSource.RequiredHttpHeaders["User-Agent"]);
    }

    [Fact]
    public async Task GetChannelItemMediaInfo_ShouldFindEveryListedItem_WithTheDefaultSearchSettings()
    {
        // Arrange
        var search = new SearchOptions();
        var plan = DownloadPlanner.CreatePlan(new VideoInfo { Title = "Sport im Westen" }, PlanSettings.Of(_subscription));
        var versions = Enumerable.Range(0, search.PageSize * search.MaxPages).Select(number => new PlannedVersion(CreateItem(TimeSpan.Zero) with { Id = $"{number}" }, plan)).ToList();
        _processorMock.Setup(x => x.GetChannelItemsAsync(_subscription, It.IsAny<CancellationToken>())).Returns(versions.ToAsyncEnumerable());
        _processorMock.Setup(x => x.GetStreamUrlAsync(_subscription, It.IsAny<ResultItemDto>(), It.IsAny<CancellationToken>())).ReturnsAsync("https://example.org/video.mp4");
        var query = new InternalChannelItemQuery { FolderId = "vsub:" + _subscription.Id.ToString("N") };
        var listed = (await _channel.GetChannelItems(query, CancellationToken.None)).Items;

        // Act
        var playable = 0;
        foreach (var item in listed)
        {
            playable += (await _channel.GetChannelItemMediaInfo(item.Id, CancellationToken.None)).Count();
        }

        // Assert
        Assert.Equal((5000, 5000), (listed.Count, playable));
    }

    private void SetPlan(ResultItemDto item, VideoInfo videoInfo) => _processorMock
        .Setup(x => x.GetChannelItemsAsync(_subscription, It.IsAny<CancellationToken>()))
        .Returns(new[] { new PlannedVersion(item, DownloadPlanner.CreatePlan(videoInfo, PlanSettings.Of(_subscription))) }.ToAsyncEnumerable());

    private static ResultItemDto CreateItem(TimeSpan duration) => new()
    {
        Id = "1",
        Channel = "WDR",
        Topic = "Sport im Westen",
        Title = "VfL Gummersbach gegen Füchse Berlin",
        Description = string.Empty,
        WebsiteUrl = string.Empty,
        Timestamp = new DateTimeOffset(2026, 12, 22, 19, 0, 0, TimeSpan.Zero),
        Duration = duration,
        VideoUrls = [],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
