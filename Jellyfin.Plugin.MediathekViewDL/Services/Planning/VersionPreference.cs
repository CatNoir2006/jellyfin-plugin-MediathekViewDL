using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// Which one of several versions of an episode or film suits a subscription best.
/// </summary>
public static class VersionPreference
{
    private const string German = "deu";
    private const string Unknown = "und";

    /// <summary>
    /// Rates a version: first by the order of the languages the subscription wants, then by the subtitles, those in the first
    /// language before none at all. Without a list of languages, German subtitles are best. A dubbed version is better than
    /// an original in an unknown language. At last, the better picture decides.
    /// </summary>
    /// <param name="version">The version.</param>
    /// <param name="settings">The settings of the subscription.</param>
    /// <returns>The rating, the lowest one is best.</returns>
    public static (int Soundtrack, int Subtitles, bool IsUnknown, int Quality) Rate(PlannedVersion version, BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(settings);

        var plan = version.Plan;
        var wanted = settings.SelectedAudioLanguages.Where(code => !string.IsNullOrWhiteSpace(code)).Select(AudioLanguageList.Normalize).ToList();
        var soundtrack = GetPosition(wanted, plan.Language);
        if (plan.IsOriginal == true)
        {
            // "und" in the list means the original in any language.
            soundtrack = Math.Min(soundtrack, GetPosition(wanted, Unknown));
        }

        // Whoever wants German reads German, wherever it stands in the list. And "und" is no language to read.
        var readable = wanted.Where(language => language is not (German or Unknown)).ToList();
        if (readable.Count == 0 || wanted.Contains(German))
        {
            readable.Insert(0, German);
        }

        var subtitles = plan.SubtitleLanguage is null ? 1 : GetPosition(readable, plan.SubtitleLanguage) is var position and > 0 ? position + 1 : 0;
        return (soundtrack, subtitles, plan.Language == Unknown, -version.Entry.VideoUrls.Select(video => video.Quality).DefaultIfEmpty().Max());
    }

    private static int GetPosition(List<string> languages, string language) => languages.IndexOf(language) is >= 0 and var position ? position : languages.Count;
}
