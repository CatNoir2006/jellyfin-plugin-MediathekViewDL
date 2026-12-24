using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Reads the programme, season and episode of an arte video from its page URL.
/// </summary>
/// <remarks>
/// arte names its pages ".../123331-017-A/ashes-to-ashes-zurueck-in-die-80er-staffel-3-1-8/" -
/// season 3, episode 1 of 8 - while MediathekView passes the title on without the season:
/// "Ashes to Ashes – Zurück in die 80er - (1/8)". Seasons 1, 2 and 3 of an episode then had the
/// same title, were written to the same file, and only one of them ever arrived; the others counted
/// as downloaded because the file existed.
/// The pages in other languages have another name, but the same number: "/fr/videos/123331-017-A/...-saison-3-1-8/".
/// </remarks>
public static partial class ArteEpisodeUrl
{
    private const string SeasonWords = "staffel|saison|season|stagione|temporada|sezon";

    /// <summary>
    /// Reads the number of the programme, "123331-017-A". It is the same on the pages of all languages.
    /// </summary>
    /// <param name="url">The item's website URL.</param>
    /// <returns>The number, or null if the URL is no arte page of a video.</returns>
    public static string? GetProgramme(string? url)
    {
        var page = MatchPage(url);
        return page is null ? null : page.Groups["programme"].Value.ToUpperInvariant();
    }

    /// <summary>
    /// Reads the number of the programme from the address of its video, ".../136819-000-A.m3u8". For files from before the plugin
    /// noted the page.
    /// </summary>
    /// <param name="videoUrl">The address of the video.</param>
    /// <returns>The number, or null if it is not certain: with another letter, it can differ from that of the page.</returns>
    public static string? GetProgrammeOfVideo(string? videoUrl) =>
        Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri) && uri.Host.Contains("arte", StringComparison.OrdinalIgnoreCase) && VideoFile().Match(uri.AbsolutePath) is { Success: true } match
            ? match.Groups["programme"].Value
            : null;

    /// <summary>
    /// Tells whether a programme is one of many with the same title: "125544-222-A" is number 222 of its series, "093651-000-A"
    /// stands alone.
    /// </summary>
    /// <param name="programme">The number of the programme.</param>
    /// <returns>True if it is part of a series.</returns>
    public static bool IsPartOfSeries(string programme) => !programme.Contains("-000-", StringComparison.Ordinal);

    /// <summary>
    /// Orders the pages of a programme: the German one first, then the French one, on which arte shows the most, then the others.
    /// </summary>
    /// <param name="url">The item's website URL.</param>
    /// <returns>The rank, lower is better. All URLs that are no page of arte have the same.</returns>
    public static string GetPageRank(string? url) => MatchPage(url)?.Groups["language"].Value.ToLowerInvariant() switch
    {
        null or "de" => "0",
        "fr" => "1",
        var language => "2" + language,
    };

    /// <summary>
    /// Reads season and episode from an arte page URL.
    /// </summary>
    /// <param name="url">The item's website URL.</param>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <returns>True if the URL is an arte page whose name ends in "staffel-S-E-T", in any of arte's languages.</returns>
    public static bool TryParse(string? url, out int season, out int episode)
    {
        return TryRead(SeasonEpisodeSlug().Match(GetPath(url) ?? string.Empty), out season, out episode);
    }

    /// <summary>
    /// Reads season and episode from the title of an arte page, where the address only counts the episodes:
    /// "Hungry (5/6) - Temporada 2" on the Spanish and Polish pages, sometimes "Temporada 2 (5/6)".
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="season">The season number.</param>
    /// <param name="episode">The episode number.</param>
    /// <returns>True if the title has a counter and a season.</returns>
    public static bool TryParseTitle(string title, out int season, out int episode) => TryRead(CounterAndSeason().Match(title), out season, out episode);

    /// <summary>
    /// Removes the season from a title in any of arte's languages, once it is known.
    /// </summary>
    /// <param name="title">The title, e.g. "Beforeigners - Saison 2 (6/6)".</param>
    /// <returns>The title without the season.</returns>
    public static string RemoveSeason(string title) => Season().Replace(title, string.Empty).Trim();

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

    private static bool TryRead(Match match, out int season, out int episode)
    {
        season = 0;
        episode = 0;
        if (!match.Success)
        {
            return false;
        }

        season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
        episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
        return season > 0 && episode > 0 && episode <= int.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture);
    }

    private static string? GetPath(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.EndsWith("arte.tv", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsolutePath
            : null;
    }

    private static Match? MatchPage(string? url)
    {
        return GetPath(url) is { } path && VideoPage().Match(path) is { Success: true } match ? match : null;
    }

    [GeneratedRegex(@"^/(?<language>[a-z]{2})/videos/(?<programme>\d{6}-\d{3}-[A-Z])(?:/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex VideoPage();

    // ".../136819-000-A.m3u8", ".../129848-012-A_EQ_0_VA-STA_1.mp4"
    [GeneratedRegex(@"/(?<programme>\d{6}-\d{3}-A)[._][^/]*$")]
    private static partial Regex VideoFile();

    [GeneratedRegex("-(?:" + SeasonWords + @")-(?<season>\d{1,3})-(?<episode>\d{1,3})-(?<total>\d{1,3})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisodeSlug();

    [GeneratedRegex(@"(?:\b(?:" + SeasonWords + @")\s+(?<season>\d{1,3})\s*)?\(\s*(?<episode>\d{1,3})\s*/\s*(?<total>\d{1,3})\s*\)(?(season)|.*?\b(?:" + SeasonWords + @")\s+(?<season>\d{1,3})\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CounterAndSeason();

    [GeneratedRegex(@"\s*[-–]?\s*\b(?:" + SeasonWords + @")\s+\d{1,3}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Season();

    [GeneratedRegex(@"\s*[-–]?\s*\(\s*\d{1,3}\s*/\s*\d{1,3}\s*\)\s*$")]
    private static partial Regex TrailingCounter();

    [GeneratedRegex(@"^\s*(?<name>[^\s(].*?)\s*[-–]?\s*\(\s*\d{1,3}\s*/\s*\d{1,3}\s*\)")]
    private static partial Regex NameBeforeCounter();
}
