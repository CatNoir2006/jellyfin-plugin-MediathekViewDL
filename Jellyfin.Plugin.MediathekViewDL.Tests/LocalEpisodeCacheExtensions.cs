using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

internal static class LocalEpisodeCacheExtensions
{
    public static string? GetExistingFilePath(this LocalEpisodeCache cache, VideoInfo videoInfo) => cache.GetExistingFilePaths(videoInfo).FirstOrDefault();

    public static bool Contains(this LocalEpisodeCache cache, VideoInfo videoInfo) => cache.GetExistingFilePath(videoInfo) is not null;

    public static bool Contains(this LocalEpisodeCache cache, int? season, int? episode, int? absolute, string language = "deu", int? part = null) =>
        cache.Contains(new VideoInfo { SeasonNumber = season, EpisodeNumber = episode, AbsoluteEpisodeNumber = absolute, Language = language, PartNumber = part });
}
