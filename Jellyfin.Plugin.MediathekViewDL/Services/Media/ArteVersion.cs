using System;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// A version of an arte programme, read from the address of its video.
/// </summary>
/// <remarks>
/// arte names every version in the address of the video: ".../VF-STF/..." or "..._VOA-STE[ITA]_...". MediathekView
/// passes on only "(Originalversion)", "(mit Untertitel)" and "(Audiodeskription)", and nothing at all for the French
/// version on arte's French page, which then counted as German.
/// </remarks>
/// <param name="Language">The 3-letter ISO code of the soundtrack, "und" for an original version in a language arte does not name.</param>
/// <param name="SubtitleLanguage">The 3-letter ISO code of the subtitles, "und" for a language the plugin does not know, or null if there are none.</param>
/// <param name="HasAudioDescription">Whether the soundtrack has an audio description.</param>
/// <param name="IsOriginal">Whether it is the original version, not a dubbed one.</param>
public sealed partial record ArteVersion(string Language, string? SubtitleLanguage, bool HasAudioDescription, bool IsOriginal)
{
    private const string Unknown = "und";

    // "VA" German, "VF" French, "VE[ESP]" Spanish; with an "O" the original in this language. "VO" is the original
    // in any other language and "VOEU[...]" one in several languages. "-ST" and "-STM" name the subtitles.
    private const string CodePattern = @"(?:V(?<original>O)(?<language>[AF]|E\[[A-Z]{3}\]|EU\[[A-Z]{3}\])?|V(?<language>[AF]|E\[[A-Z]{3}\]))(?<description>AUD)?(?:-STM?(?<subtitle>[AF]|E\[[A-Z]{3}\]))?";

    /// <summary>
    /// Reads the version from the address of a video.
    /// </summary>
    /// <param name="videoUrl">The address.</param>
    /// <returns>The version, or null if the address does not name one.</returns>
    public static ArteVersion? Parse(string? videoUrl) => FromCode(ReadCode(videoUrl));

    /// <summary>
    /// Reads arte's code of the version from the address of a video.
    /// </summary>
    /// <param name="videoUrl">The address.</param>
    /// <returns>The code, e.g. "VOF-STE[ITA]", or null if the address does not name one.</returns>
    public static string? ReadCode(string? videoUrl)
    {
        // The brackets are encoded in some addresses.
        var match = CodeInAddress().Match(Uri.UnescapeDataString(videoUrl ?? string.Empty));
        return match.Success ? match.Groups["code"].Value : null;
    }

    /// <summary>
    /// Describes a version by arte's code.
    /// </summary>
    /// <param name="code">The code, e.g. "VOF-STE[ITA]".</param>
    /// <returns>The version, or null if it is no such code.</returns>
    public static ArteVersion? FromCode(string? code)
    {
        var match = VersionCode().Match(code ?? string.Empty);
        if (!match.Success)
        {
            return null;
        }

        var subtitle = match.Groups["subtitle"];
        return new ArteVersion(
            GetLanguage(match.Groups["language"].Value),
            subtitle.Success ? GetLanguage(subtitle.Value) : null,
            match.Groups["description"].Success,
            match.Groups["original"].Success);
    }

    /// <summary>
    /// Tells whether a subtitle file of arte is in another language than German.
    /// </summary>
    /// <param name="subtitleUrl">The address, e.g. ".../129848-012-A_st_VO-ITA_44083265_7983144.vtt".</param>
    /// <returns>True for a foreign subtitle of arte, false for a German one and for all other addresses.</returns>
    public static bool IsForeignSubtitle(string? subtitleUrl) => ForeignSubtitle().IsMatch(subtitleUrl ?? string.Empty);

    private static string GetLanguage(string code) => code switch
    {
        "A" => "deu",
        "F" => "fra",
        "E[ANG]" => "eng",
        "E[ESP]" => "spa",
        "E[ITA]" => "ita",
        "E[POL]" => "pol",
        "E[ROU]" => "ron",
        _ => Unknown,
    };

    [GeneratedRegex(@"[/_](?<code>" + CodePattern + ")[/_]")]
    private static partial Regex CodeInAddress();

    [GeneratedRegex("^" + CodePattern + "$")]
    private static partial Regex VersionCode();

    // "VA-ALL" and "VA-MAL" for the German version, "VO-ALL" for the original
    [GeneratedRegex(@"_st_(?!VA-|VO-ALL[_.])[A-Z]{2}-[A-Z]{3}[_.]")]
    private static partial Regex ForeignSubtitle();
}
