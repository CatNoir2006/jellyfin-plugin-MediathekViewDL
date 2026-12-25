using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.History;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// What gets into the download history.
/// </summary>
public class HistoryEpisodeFactoryTests
{
    private static readonly DateTimeOffset _broadcast = new(2026, 12, 22, 20, 15, 0, TimeSpan.FromHours(1));

    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly VideoInfo _info = new()
    {
        Topic = "Beforeigners",
        Title = "Folge 5",
        SeasonNumber = 2,
        EpisodeNumber = 5,
        AbsoluteEpisodeNumber = 11,
        PartNumber = 1,
        Language = "nor",
        HasAudiodescription = true,
        HasClearLanguage = true,
    };

    [Fact]
    public void OfDownload_ShouldKeepEverythingThatIsKnown()
    {
        // Arrange
        var job = CreateJob(_info, new GroupKey("104439-005-A", GroupKeyOrigin.Arte, new VideoRole(VideoKind.Programme, 1)));

        // Act
        var episode = HistoryEpisodeFactory.OfDownload(job, _subscriptionId);

        // Assert
        AssertEpisode(episode, "104439-005-A", GroupKeyOrigin.Arte);
        var version = episode.Versions.First();
        Assert.Equal(("VO", "nor", true, false, true), (version.ItemId, version.Language, version.HasAudiodescription, version.HasSignLanguage, version.HasClearLanguage));
        Assert.Equal(
            [
                "Downloaded https://arte.tv/vo.m3u8 VO /serien/Folge.MKA Folge 5 nor",
                "Downloaded https://arte.tv/vo.vtt VO /serien/Folge.nor.vtt Folge 5 nor",
                "Replaced https://arte.tv/vo.mp4 VO - Folge 5 nor",
                "Replaced https://arte.tv/entry.mp4 entry - Folge 5 nor",
            ],
            episode.Describe());
        Assert.Equal([FileType.Audio, FileType.Subtitle, null, null], episode.Versions.SelectMany(other => other.Files).Select(file => file.Type));
        Assert.All(episode.Versions.SelectMany(other => other.Files), file => Assert.InRange(DateTime.UtcNow - file.CreatedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void OfDownload_ShouldLeaveOpenWhatIsNotKnown()
    {
        // Arrange: a key that the plugin made up is another one in the next run
        var job = CreateJob(new VideoInfo { Title = "Film", Language = string.Empty }, new GroupKey("VO", GroupKeyOrigin.Derived, new VideoRole(VideoKind.Programme, null)));
        job.MediaMetadata = null;

        // Act
        var episode = HistoryEpisodeFactory.OfDownload(job, null);

        // Assert
        Assert.Null(episode.SubscriptionId);
        Assert.Null(episode.GroupKey);
        Assert.Null(episode.GroupKeyOrigin);
        Assert.Null(episode.SeriesName);
        Assert.Null(episode.BroadcastAt);
        Assert.Null(episode.Versions.First().Language);
    }

    [Theory]
    [InlineData(true, false, VideoKind.Trailer)]
    [InlineData(false, true, VideoKind.Interview)]
    [InlineData(false, false, VideoKind.Programme)]
    public void OfDownload_ShouldKeepTrailersApart(bool isTrailer, bool isInterview, VideoKind expected)
    {
        // Act
        var episode = HistoryEpisodeFactory.OfDownload(CreateJob(_info with { IsTrailer = isTrailer, IsInterview = isInterview }, null), _subscriptionId);

        // Assert
        Assert.Equal(expected, episode.Kind);
    }

    [Theory]
    [InlineData("/film.mkv", FileType.Video)]
    [InlineData("/film.mp4", FileType.Video)]
    [InlineData("/film", FileType.Video)]
    [InlineData("/film.deu.default.mka", FileType.Audio)]
    [InlineData("/film.strm", FileType.Strm)]
    [InlineData("/film.ttml", FileType.Subtitle)]
    public void OfLibrary_ShouldNameTheFile(string path, FileType expected)
    {
        // Act
        var episode = HistoryEpisodeFactory.OfLibrary(CreateVersion(), path, _subscriptionId);

        // Assert
        AssertEpisode(episode, "gruppe", GroupKeyOrigin.MediathekView);
        Assert.Equal([$"Library - VO {path} Folge 5 nor"], episode.Describe());
        Assert.Equal(expected, episode.Versions.Single().Files.Single().Type);
    }

    [Fact]
    public void OfReplaced_ShouldBelongToTheSameEpisode()
    {
        // Act
        var episode = HistoryEpisodeFactory.OfReplaced(CreateVersion(), CreateEntry("entry", "https://arte.tv/entry.mp4"), _subscriptionId);

        // Assert
        AssertEpisode(episode, "gruppe", GroupKeyOrigin.MediathekView);
        Assert.Equal(["Replaced https://arte.tv/entry.mp4 entry - Folge 5 nor"], episode.Describe());
    }

    private void AssertEpisode(HistoryEpisode episode, string key, GroupKeyOrigin origin)
    {
        Assert.Equal((_subscriptionId, key, origin, VideoKind.Programme, 1), (episode.SubscriptionId, episode.GroupKey, episode.GroupKeyOrigin, episode.Kind, episode.PartNumber));
        Assert.Equal(("Beforeigners", "Folge 5", 2, 5, 11), (episode.SeriesName, episode.Title, episode.SeasonNumber, episode.EpisodeNumber, episode.AbsoluteEpisodeNumber));
        Assert.Equal((_broadcast.UtcDateTime, DateTimeKind.Utc), (episode.BroadcastAt!.Value, episode.BroadcastAt.Value.Kind));
    }

    private static DownloadJob CreateJob(VideoInfo info, GroupKey? group)
    {
        var job = new DownloadJob
        {
            ItemId = "VO",
            Group = group,
            Title = info.Title,
            ItemInfo = info,
            MediaMetadata = new MediaMetadata { Timestamp = _broadcast },
            ReplacedItems = [("VO", "https://arte.tv/vo.mp4"), ("entry", "https://arte.tv/entry.mp4")],
        };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://arte.tv/vo.m3u8", DestinationPath = "/serien/Folge.MKA" });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://arte.tv/vo.vtt", DestinationPath = "/serien/Folge.nor.vtt" });
        return job;
    }

    private PlannedVersion CreateVersion() => new(CreateEntry("VO", "https://arte.tv/vo.m3u8"), DownloadPlanner.CreatePlan(_info, PlanSettings.Default(_info.Topic)))
    {
        Group = new GroupKey("gruppe", GroupKeyOrigin.MediathekView, new VideoRole(VideoKind.Programme, 1)),
    };

    private static ResultItemDto CreateEntry(string id, string url) => new()
    {
        Id = id,
        Title = "Folge 5 (Originalversion)",
        Topic = "Beforeigners",
        Channel = "ARTE.DE",
        Description = string.Empty,
        Timestamp = _broadcast,
        VideoUrls = [new VideoUrlDto { Url = url, Quality = 3 }],
        SubtitleUrls = [],
        ExternalIds = [],
    };
}
