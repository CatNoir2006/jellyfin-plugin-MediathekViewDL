using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Finds search results that only repeat another result with subtitles burned into the picture.
/// </summary>
/// <remarks>
/// MediathekView turns arte's burned-in subtitle versions into results of their own ("ARTE provides
/// subs as a new video"): next to "Title" and "Title (Originalversion)" come "Title (mit Untertitel)"
/// and "Title (Originalversion mit Untertitel)" - the same audio, with the subtitles part of the
/// image. Downloaded, each became a second copy of the episode under another name. Such a result is
/// left out only when its counterpart without burned-in subtitles is listed too: MediathekView
/// sometimes offers an original version only with subtitles, and then that is the one to keep.
/// The subtitles themselves are read as separate files from the stream.
/// </remarks>
public static class BurnedInSubtitleVariants
{
    private static readonly (string Suffix, string CounterpartSuffix)[] _variants =
    {
        (" (Originalversion mit Untertitel)", " (Originalversion)"),
        (" (mit Untertitel)", string.Empty),
    };

    /// <summary>
    /// Returns the results that have a counterpart without burned-in subtitles among <paramref name="results"/>.
    /// </summary>
    /// <param name="results">All results of one search.</param>
    /// <returns>The duplicates, compared by reference.</returns>
    public static IReadOnlySet<ResultItemDto> FindDuplicates(IReadOnlyCollection<ResultItemDto> results)
    {
        var duplicates = new HashSet<ResultItemDto>(ReferenceEqualityComparer.Instance);
        if (results.Count < 2)
        {
            return duplicates;
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            keys.Add(Key(result, result.Title));
        }

        foreach (var result in results.Where(result => !HasSubtitleTrack(result)))
        {
            foreach (var (suffix, counterpartSuffix) in _variants)
            {
                if (!result.Title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var counterpartTitle = result.Title[..^suffix.Length] + counterpartSuffix;
                if (keys.Contains(Key(result, counterpartTitle)))
                {
                    duplicates.Add(result);
                }

                break;
            }
        }

        return duplicates;
    }

    // Newer entries have a playlist, where the subtitles are a track of their own and the picture is clean.
    private static bool HasSubtitleTrack(ResultItemDto result) =>
        result.VideoUrls.Any(video => ArteVersion.ReadCode(video.Url) is not null && HlsLiveStreamDetector.IsHlsUrl(video.Url));

    private static string Key(ResultItemDto result, string title) => result.Channel + "\u001f" + result.Topic + "\u001f" + title.Trim();
}
