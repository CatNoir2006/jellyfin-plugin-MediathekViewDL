using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Library;

/// <summary>
/// Cache for local episodes to enable fast duplicate detection.
/// </summary>
/// <remarks>
/// Every version of an episode counts on its own: the regular one, another language, audio description,
/// sign language and plain language. Having one of them says nothing about the others.
/// </remarks>
public class LocalEpisodeCache
{
    private readonly Dictionary<(int Season, int Episode, EpisodeVersion Version), List<(int? Part, string Path)>> _seasonEpisodes = new();
    private readonly Dictionary<(int Absolute, EpisodeVersion Version), List<(string? Title, string Path)>> _absoluteEpisodes = new();

    /// <summary>
    /// Gets the count of unique Season/Episode pairs in the cache.
    /// </summary>
    public int SeasonEpisodeCount => _seasonEpisodes.Keys.Select(key => (key.Season, key.Episode)).Distinct().Count();

    /// <summary>
    /// Gets the count of unique Absolute Episode numbers in the cache.
    /// </summary>
    public int AbsoluteEpisodeCount => _absoluteEpisodes.Keys.Select(key => key.Absolute).Distinct().Count();

    /// <summary>
    /// Adds an episode to the cache.
    /// </summary>
    /// <param name="videoInfo">Number and version of the episode.</param>
    /// <param name="filePath">The full path to the file.</param>
    /// <param name="absoluteTitle">
    /// The title that has to match along with the absolute number, or null if the number is enough. Absolute
    /// numbers are not always unique: "Filme" has a fourth part of several series, and "(1963)" is a year.
    /// </param>
    public void Add(VideoInfo videoInfo, string filePath, string? absoluteTitle = null)
    {
        if (videoInfo == null)
        {
            return;
        }

        var version = EpisodeVersion.Of(videoInfo);
        if (videoInfo.SeasonNumber.HasValue && videoInfo.EpisodeNumber.HasValue)
        {
            var key = (videoInfo.SeasonNumber.Value, videoInfo.EpisodeNumber.Value, version);
            if (!_seasonEpisodes.TryGetValue(key, out var files))
            {
                files = [];
                _seasonEpisodes[key] = files;
            }

            files.Add((videoInfo.PartNumber, filePath));
        }

        if (videoInfo.AbsoluteEpisodeNumber.HasValue)
        {
            var key = (videoInfo.AbsoluteEpisodeNumber.Value, version);
            if (!_absoluteEpisodes.TryGetValue(key, out var files))
            {
                files = [];
                _absoluteEpisodes[key] = files;
            }

            files.Add((absoluteTitle is null ? null : Normalize(absoluteTitle), filePath));
        }
    }

    /// <summary>
    /// Adds an episode without audio description, sign language or plain language to the cache.
    /// </summary>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <param name="absolute">The absolute episode number.</param>
    /// <param name="filePath">The full path to the file.</param>
    /// <param name="language">The language code (default "deu").</param>
    /// <param name="part">The part, if the file is only one part of the episode.</param>
    public void Add(int? season, int? episode, int? absolute, string filePath, string language = "deu", int? part = null)
        => Add(CreateVideoInfo(season, episode, absolute, language, part), filePath);

    /// <summary>
    /// Checks if the cache contains the episode described in the VideoInfo object, in the same version.
    /// </summary>
    /// <param name="videoInfo">The video info object to check.</param>
    /// <returns>True if the episode exists in the cache, otherwise false.</returns>
    public bool Contains(VideoInfo videoInfo) => GetExistingFilePath(videoInfo) != null;

    /// <summary>
    /// Checks if the cache contains the specified episode, without audio description, sign language or plain language.
    /// </summary>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <param name="absolute">The absolute episode number.</param>
    /// <param name="language">The language code (default "deu").</param>
    /// <param name="part">The part, if only one part of the episode is wanted.</param>
    /// <returns>True if the episode exists in the cache, otherwise false.</returns>
    public bool Contains(int? season, int? episode, int? absolute, string language = "deu", int? part = null)
        => Contains(CreateVideoInfo(season, episode, absolute, language, part));

    /// <summary>
    /// Gets the file path for an existing episode if found in the cache in the same version.
    /// </summary>
    /// <param name="videoInfo">The video info object to search for.</param>
    /// <returns>The full file path if found, otherwise null.</returns>
    public string? GetExistingFilePath(VideoInfo videoInfo)
    {
        if (videoInfo == null)
        {
            return null;
        }

        var version = EpisodeVersion.Of(videoInfo);
        if (FindSeasonEpisode(videoInfo.SeasonNumber, videoInfo.EpisodeNumber, version, videoInfo.PartNumber) is { } seasonEpisodePath)
        {
            return seasonEpisodePath;
        }

        return FindAbsoluteEpisode(videoInfo.AbsoluteEpisodeNumber, version, videoInfo.Title);
    }

    // File names have "_" for characters that are not allowed there.
    private static string Normalize(string title) => string.Concat(title.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static VideoInfo CreateVideoInfo(int? season, int? episode, int? absolute, string language, int? part) => new()
    {
        SeasonNumber = season,
        EpisodeNumber = episode,
        AbsoluteEpisodeNumber = absolute,
        Language = language,
        PartNumber = part,
    };

    private string? FindSeasonEpisode(int? season, int? episode, EpisodeVersion version, int? part)
    {
        if (!season.HasValue || !episode.HasValue || !_seasonEpisodes.TryGetValue((season.Value, episode.Value, version), out var files))
        {
            return null;
        }

        // A file without a part number may be the whole episode, so it counts for every part.
        return files.LastOrDefault(f => f.Part is null || part is null || f.Part == part).Path;
    }

    private string? FindAbsoluteEpisode(int? absolute, EpisodeVersion version, string title)
    {
        if (!absolute.HasValue || !_absoluteEpisodes.TryGetValue((absolute.Value, version), out var files))
        {
            return null;
        }

        // The file name may go on after the title, e.g. with the configured suffix or "[AD]".
        var wanted = Normalize(title);
        return files.LastOrDefault(f => f.Title is null || (wanted.Length > 0 && f.Title.StartsWith(wanted, StringComparison.Ordinal))).Path;
    }

    private readonly record struct EpisodeVersion(string Language, bool HasAudiodescription, bool HasSignLanguage, bool HasClearLanguage)
    {
        public static EpisodeVersion Of(VideoInfo videoInfo) => new(
            videoInfo.Language.ToLowerInvariant(),
            videoInfo.HasAudiodescription,
            videoInfo.HasSignLanguage,
            videoInfo.HasClearLanguage);
    }
}
