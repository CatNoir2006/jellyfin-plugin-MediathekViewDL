using Jellyfin.Plugin.MediathekViewDL.Channels;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.MediaEncoding;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class MediathekChannelTests : IDisposable
{
    private readonly Subscription _subscription = new() { Id = Guid.NewGuid(), Name = "Sport im Westen", IsEnabled = true, IsVirtual = true };
    private readonly Mock<ISubscriptionProcessor> _processorMock = new();
    private readonly MediathekChannel _channel;

    public MediathekChannelTests()
    {
        var configuration = new PluginConfiguration();
        configuration.Subscriptions.Add(_subscription);
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(configuration);

        _channel = new MediathekChannel(
            Mock.Of<ILogger<MediathekChannel>>(),
            configurationMock.Object,
            _processorMock.Object,
            Mock.Of<IMediaEncoder>(),
            Mock.Of<IUrlValidationService>());
    }

    public void Dispose() => _channel.Dispose();

    [Theory]
    [InlineData(1800, 1800L)]
    [InlineData(0, null)] // livestream, MediathekView sends no duration
    public async Task RunTimeTicks_ShouldBeUnknown_WhenTheEntryHasNoDuration(int seconds, long? expectedSeconds)
    {
        // Arrange
        var item = new ResultItemDto
        {
            Id = "1",
            Channel = "WDR",
            Topic = "Sport im Westen",
            Title = "VfL Gummersbach gegen Füchse Berlin",
            Description = string.Empty,
            WebsiteUrl = string.Empty,
            Timestamp = new DateTimeOffset(2026, 12, 22, 19, 0, 0, TimeSpan.Zero),
            Duration = TimeSpan.FromSeconds(seconds),
            VideoUrls = [],
            SubtitleUrls = [],
            ExternalIds = [],
        };
        _processorMock
            .Setup(x => x.GetChannelItemsAsync(_subscription, It.IsAny<CancellationToken>()))
            .Returns(new[] { (item, new VideoInfo { Title = item.Title }) }.ToAsyncEnumerable());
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
}
