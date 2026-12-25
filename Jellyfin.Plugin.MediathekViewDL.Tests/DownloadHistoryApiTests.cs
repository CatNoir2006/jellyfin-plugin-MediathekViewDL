using Jellyfin.Plugin.MediathekViewDL.Api.Controller;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// What the page shows of the download history.
/// </summary>
public class DownloadHistoryApiTests
{
    private static readonly DateTime _time = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly DownloadsController _controller;

    public DownloadHistoryApiTests()
    {
        _controller = new DownloadsController(
            Mock.Of<IDownloadQueueManager>(),
            _historyMock.Object,
            Mock.Of<IConfigurationProvider>(),
            Mock.Of<IEnrichmentService>(),
            Mock.Of<IFileNameBuilderService>(),
            Mock.Of<IDownloadJobFactory>(),
            Mock.Of<ILogger<DownloadsController>>());
        _historyMock.Setup(x => x.GetRecentAsync(It.IsAny<int>())).ReturnsAsync(
            [
                new HistoryEpisode
                {
                    Id = 11,
                    SubscriptionId = _subscriptionId,
                    Title = "Ente",
                    SeriesName = "Karambolage",
                    SeasonNumber = 2,
                    EpisodeNumber = 5,
                    Versions =
                    [
                        new HistoryVersion { ItemId = "fra", Language = "fra", Files = [CreateFile(1, "/Ente.mkv", 0), CreateFile(2, "/Ente.vtt", 0)] },
                        new HistoryVersion { ItemId = "replaced", Language = "deu", Files = [CreateFile(3, null, 9)] },
                        new HistoryVersion { ItemId = "deu", Language = "deu", Files = [CreateFile(4, "/Ente.deu.default.mka", 5)] },
                        new HistoryVersion { ItemId = "found", Files = [CreateFile(5, "/Ente.mkv", 3)] },
                    ],
                },
                new HistoryEpisode { Title = "Gerade zurückgesetzt" },
                new HistoryEpisode { Id = 12, Versions = [new HistoryVersion { Files = [CreateFile(6, "/hand/Film.mp4", 4)] }] },
            ]);
    }

    [Fact]
    public async Task GetGroupedDownloadHistory_ShouldShowTheFilesOfAllVersions()
    {
        // Act
        var groups = await GetAsync(_controller.GetGroupedDownloadHistory(7));

        // Assert: a file once, although two entries led to it, and the empty ID for a download by hand
        _historyMock.Verify(x => x.GetRecentAsync(7), Times.Once);
        Assert.Equal(
            [(11, _subscriptionId, "Ente", "Karambolage - S02E05 - Ente", "deu", _time.AddMinutes(5)), (12, Guid.Empty, string.Empty, "Film.mp4", string.Empty, _time.AddMinutes(4))],
            groups.Select(group => (group.Id, group.SubscriptionId, group.Title, group.DisplayName, group.ItemId, group.LatestTimestamp.UtcDateTime)));
        Assert.Equal(["/Ente.deu.default.mka deu", "/Ente.mkv ", "/Ente.vtt fra"], groups[0].Entries.Select(entry => $"{entry.DownloadPath} {entry.Language}"));
    }

    [Fact]
    public async Task GetDownloadHistory_ShouldListTheNewestFiles()
    {
        // Act
        var files = await GetAsync(_controller.GetDownloadHistory(3));

        // Assert
        _historyMock.Verify(x => x.GetRecentAsync(3), Times.Once);
        Assert.Equal([(4, "deu", "Ente"), (6, string.Empty, string.Empty), (5, "found", "Ente")], files.Select(file => (file.Id, file.ItemId, file.Title)));
        Assert.Equal(("https://arte.tv/4", TimeSpan.Zero), (files[0].VideoUrl, files[0].Timestamp.Offset));
    }

    private static async Task<List<T>> GetAsync<T>(Task<ActionResult<IEnumerable<T>>> request) =>
        Assert.IsAssignableFrom<IEnumerable<T>>(Assert.IsType<OkObjectResult>((await request).Result).Value).ToList();

    private static HistoryFile CreateFile(int id, string? path, int minutes) => new() { Id = id, Path = path, Url = $"https://arte.tv/{id}", CreatedAt = _time.AddMinutes(minutes) };
}
