using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// A subscription's list of wanted languages, e.g. "deu, eng". The plugin names languages with
/// three-letter ISO 639-2 codes ("deu", "eng"); common two-letter and bibliographic spellings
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
    };

    /// <summary>
    /// Reads a configured list ("deu, eng" or one per line).
    /// </summary>
    /// <param name="configured">The configured text.</param>
    /// <returns>The normalized codes; empty when nothing is configured.</returns>
    public static IReadOnlySet<string> Parse(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return configured
            .Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Maps a language code to the three-letter code the plugin uses.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The normalized code.</returns>
    public static string Normalize(string code)
    {
        var trimmed = code.Trim();
        return _aliases.TryGetValue(trimmed, out var normalized) ? normalized : trimmed.ToLowerInvariant();
    }

    /// <summary>
    /// Tells whether a version in <paramref name="language"/> is wanted.
    /// </summary>
    /// <param name="configured">The subscription's list; empty means every language.</param>
    /// <param name="language">The version's language ("und" when unknown).</param>
    /// <returns>True when the version is wanted.</returns>
    public static bool Allows(string? configured, string? language)
    {
        var wanted = Parse(configured);
        return wanted.Count == 0 || wanted.Contains(Normalize(string.IsNullOrWhiteSpace(language) ? "und" : language));
    }
}
