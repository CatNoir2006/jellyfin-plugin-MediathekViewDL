using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Names an episode for the user. All episodes of a series can have the same title, "Mörderische Zeiten".
/// </summary>
public static partial class EpisodeLabel
{
    /// <summary>
    /// Puts the number of an episode in front of its title.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="season">The season, if it is known.</param>
    /// <param name="episode">The number within the season, if it is known.</param>
    /// <param name="absoluteEpisode">The number across all seasons, if it is known.</param>
    /// <param name="part">The part, if the episode is split.</param>
    /// <param name="seriesName">The series to start with, or null if everybody knows it.</param>
    /// <returns>"Beforeigners - S01E02 - Mörderische Zeiten", or only the title if there is no number.</returns>
    public static string AddTo(string title, int? season, int? episode, int? absoluteEpisode, int? part, string? seriesName = null)
    {
        var number = season is not null && episode is not null ? string.Create(CultureInfo.InvariantCulture, $"S{season:D2}E{episode:D2}")
            : absoluteEpisode is not null ? string.Create(CultureInfo.InvariantCulture, $"Folge {absoluteEpisode}")
            : null;

        // The user can keep the title of the broadcaster, "Das Brot (S01/E02)".
        if (number is null || Number().IsMatch(title))
        {
            return title;
        }

        number += part is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" Teil {part}");
        return string.Join(" - ", new[] { seriesName, number, title }.Where(text => !string.IsNullOrWhiteSpace(text)));
    }

    [GeneratedRegex(@"S\d+\s*/?\s*E\d+", RegexOptions.IgnoreCase)]
    private static partial Regex Number();
}
