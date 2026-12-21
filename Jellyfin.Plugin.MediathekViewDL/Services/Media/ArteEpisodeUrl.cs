using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Reads season and episode of an arte series episode from its page URL.
/// </summary>
/// <remarks>
/// arte names its pages ".../123331-017-A/ashes-to-ashes-zurueck-in-die-80er-staffel-3-1-8/" -
/// season 3, episode 1 of 8 - while MediathekView passes the title on without the season:
/// "Ashes to Ashes – Zurück in die 80er - (1/8)". Seasons 1, 2 and 3 of an episode then had the
/// same title, were written to the same file, and only one of them ever arrived; the others counted
/// as downloaded because the file existed.
/// </remarks>
public static partial class ArteEpisodeUrl
{
    /// <summary>
    /// Reads season and episode from an arte page URL.
    /// </summary>
    /// <param name="url">The item's website URL.</param>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <returns>True if the URL is an arte page whose name ends in "staffel-S-E-T".</returns>
    public static bool TryParse(string? url, out int season, out int episode)
    {
        season = 0;
        episode = 0;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith("arte.tv", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var match = SeasonEpisodeSlug().Match(uri.AbsolutePath);
        if (!match.Success)
        {
            return false;
        }

        season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
        episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
        return season > 0 && episode > 0 && episode <= int.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Fills in season and episode from the arte page URL, unless the title already named both.
    /// </summary>
    /// <param name="videoInfo">The parsed title.</param>
    /// <param name="url">The item's website URL.</param>
    /// <returns>True if season and episode were taken from the URL.</returns>
    public static bool TryApply(VideoInfo videoInfo, string? url)
    {
        ArgumentNullException.ThrowIfNull(videoInfo);
        if (videoInfo.HasSeasonEpisodeNumbering || !TryParse(url, out var season, out var episode))
        {
            return false;
        }

        videoInfo.SeasonNumber = season;
        videoInfo.EpisodeNumber = episode;
        videoInfo.AbsoluteEpisodeNumber = null;
        videoInfo.IsShow = true;
        return true;
    }

    /// <summary>
    /// Reads the series name from a title: the part before the "(1/8)" episode counter.
    /// </summary>
    /// <param name="title">The title without the season, e.g. "Hungry - (3/6) - Crush".</param>
    /// <returns>The series name, or null if the title has no counter or nothing in front of it.</returns>
    public static string? GetSeriesName(string title)
    {
        var match = NameBeforeCounter().Match(title);
        return match.Success ? match.Groups["name"].Value : null;
    }

    /// <summary>
    /// Removes the "(1/8)" episode counter from the end of a title, once the episode number is known
    /// from elsewhere and appears in the file name as "S03E01" anyway.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The title without a trailing counter.</returns>
    public static string RemoveEpisodeCounter(string title) => TrailingCounter().Replace(title, string.Empty).Trim();

    [GeneratedRegex(@"-staffel-(?<season>\d{1,3})-(?<episode>\d{1,3})-(?<total>\d{1,3})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisodeSlug();

    [GeneratedRegex(@"\s*[-–]?\s*\(\s*\d{1,3}\s*/\s*\d{1,3}\s*\)\s*$")]
    private static partial Regex TrailingCounter();

    [GeneratedRegex(@"^\s*(?<name>[^\s(].*?)\s*[-–]?\s*\(\s*\d{1,3}\s*/\s*\d{1,3}\s*\)")]
    private static partial Regex NameBeforeCounter();
}
