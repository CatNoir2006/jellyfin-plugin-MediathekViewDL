using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// A subscription's list of wanted languages, e.g. ["deu", "eng"]. The plugin names languages with
/// three-letter ISO 639-2 codes ("deu", "eng"); two-letter and bibliographic spellings
/// ("de", "en", "ger", "fre") are accepted and mapped to them.
/// </summary>
public static class AudioLanguageList
{
    private static readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de"] = "deu",
        ["ger"] = "deu",
        ["en"] = "eng",
        ["fr"] = "fra",
        ["fre"] = "fra",
        ["es"] = "spa",
        ["it"] = "ita",
        ["nl"] = "nld",
        ["dut"] = "nld",
        ["pl"] = "pol",
        ["ru"] = "rus",
        ["tr"] = "tur",
        ["pt"] = "por",
        ["da"] = "dan",
        ["sv"] = "swe",
        ["no"] = "nor",
        ["fi"] = "fin",
        ["cs"] = "ces",
        ["cze"] = "ces",
        ["el"] = "ell",
        ["gre"] = "ell",
        ["ar"] = "ara",
        ["ja"] = "jpn",
        ["zh"] = "zho",
        ["chi"] = "zho",
        ["alb"] = "sqi",
        ["arm"] = "hye",
        ["baq"] = "eus",
        ["bur"] = "mya",
        ["geo"] = "kat",
        ["ice"] = "isl",
        ["mac"] = "mkd",
        ["mao"] = "mri",
        ["may"] = "msa",
        ["per"] = "fas",
        ["rum"] = "ron",
        ["slo"] = "slk",
        ["tib"] = "bod",
        ["wel"] = "cym",
    };

    /// <summary>
    /// Maps a language code to the three-letter code the plugin uses.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The normalized code.</returns>
    public static string Normalize(string code)
    {
        var trimmed = code.Trim();
        if (_aliases.TryGetValue(trimmed, out var normalized))
        {
            return normalized;
        }

        var lower = trimmed.ToLowerInvariant();
        return lower.Length == 2 ? GetThreeLetterCode(lower) ?? lower : lower;
    }

    private static string? GetThreeLetterCode(string twoLetterCode)
    {
        try
        {
            var threeLetterCode = CultureInfo.GetCultureInfo(twoLetterCode, predefinedOnly: true).ThreeLetterISOLanguageName;
            return threeLetterCode.Length == 3 ? threeLetterCode : null;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Tells whether a version in <paramref name="language"/> is wanted.
    /// </summary>
    /// <param name="configured">The subscription's list; empty means every language.</param>
    /// <param name="language">The version's language ("und" when unknown).</param>
    /// <returns>True when the version is wanted.</returns>
    public static bool Allows(IEnumerable<string>? configured, string? language)
    {
        var wanted = (configured ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return wanted.Count == 0 || wanted.Contains(Normalize(string.IsNullOrWhiteSpace(language) ? "und" : language));
    }
}
