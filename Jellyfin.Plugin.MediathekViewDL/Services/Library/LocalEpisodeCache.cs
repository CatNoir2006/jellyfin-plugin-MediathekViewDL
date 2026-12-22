using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Library;

/// <summary>
/// Cache for local episodes to enable fast duplicate detection.
/// </summary>
public class LocalEpisodeCache
{
    private readonly Dictionary<(int Season, int Episode, string Language), List<(int? Part, string Path)>> _seasonEpisodes = new();
    private readonly Dictionary<(int Absolute, string Language), string> _absoluteEpisodes = new();

    /// <summary>
    /// Gets the count of unique Season/Episode pairs in the cache.
    /// </summary>
    public int SeasonEpisodeCount => _seasonEpisodes.Count;

    /// <summary>
    /// Gets the count of unique Absolute Episode numbers in the cache.
    /// </summary>
    public int AbsoluteEpisodeCount => _absoluteEpisodes.Count;

    /// <summary>
    /// Adds an episode to the cache.
    /// </summary>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <param name="absolute">The absolute episode number.</param>
    /// <param name="filePath">The full path to the file.</param>
    /// <param name="language">The language code (default "deu").</param>
    /// <param name="part">The part, if the file is only one part of the episode.</param>
    public void Add(int? season, int? episode, int? absolute, string filePath, string language = "deu", int? part = null)
    {
        var lang = language.ToLowerInvariant();
        if (season.HasValue && episode.HasValue)
        {
            var key = (season.Value, episode.Value, lang);
            if (!_seasonEpisodes.TryGetValue(key, out var files))
            {
                files = [];
                _seasonEpisodes[key] = files;
            }

            files.Add((part, filePath));
        }

        if (absolute.HasValue)
        {
            _absoluteEpisodes[(absolute.Value, lang)] = filePath;
        }
    }

    /// <summary>
    /// Checks if the cache contains the episode described in the VideoInfo object.
    /// </summary>
    /// <param name="videoInfo">The video info object to check.</param>
    /// <returns>True if the episode exists in the cache, otherwise false.</returns>
    public bool Contains(VideoInfo videoInfo)
    {
        if (videoInfo == null)
        {
            return false;
        }

        return Contains(videoInfo.SeasonNumber, videoInfo.EpisodeNumber, videoInfo.AbsoluteEpisodeNumber, videoInfo.Language, videoInfo.PartNumber);
    }

    /// <summary>
    /// Checks if the cache contains the specified episode.
    /// </summary>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <param name="absolute">The absolute episode number.</param>
    /// <param name="language">The language code (default "deu").</param>
    /// <param name="part">The part, if only one part of the episode is wanted.</param>
    /// <returns>True if the episode exists in the cache, otherwise false.</returns>
    public bool Contains(int? season, int? episode, int? absolute, string language = "deu", int? part = null)
    {
        var lang = language.ToLowerInvariant();
        if (FindSeasonEpisode(season, episode, lang, part) != null)
        {
            return true;
        }

        if (absolute.HasValue && _absoluteEpisodes.ContainsKey((absolute.Value, lang)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the file path for an existing episode if found in the cache.
    /// </summary>
    /// <param name="videoInfo">The video info object to search for.</param>
    /// <returns>The full file path if found, otherwise null.</returns>
    public string? GetExistingFilePath(VideoInfo videoInfo)
    {
        if (videoInfo == null)
        {
            return null;
        }

        var lang = videoInfo.Language.ToLowerInvariant();

        if (FindSeasonEpisode(videoInfo.SeasonNumber, videoInfo.EpisodeNumber, lang, videoInfo.PartNumber) is { } seasonEpisodePath)
        {
            return seasonEpisodePath;
        }

        if (videoInfo.AbsoluteEpisodeNumber.HasValue)
        {
            if (_absoluteEpisodes.TryGetValue((videoInfo.AbsoluteEpisodeNumber.Value, lang), out var path))
            {
                return path;
            }
        }

        return null;
    }

    private string? FindSeasonEpisode(int? season, int? episode, string language, int? part)
    {
        if (!season.HasValue || !episode.HasValue || !_seasonEpisodes.TryGetValue((season.Value, episode.Value, language), out var files))
        {
            return null;
        }

        // A file without a part number may be the whole episode, so it counts for every part.
        return files.LastOrDefault(f => f.Part is null || part is null || f.Part == part).Path;
    }
}
