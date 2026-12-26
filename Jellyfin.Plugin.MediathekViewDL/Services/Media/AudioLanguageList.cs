using System;
using System.Collections.Generic;
using System.Linq;
using Broadcasters.Api;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// A subscription's list of wanted languages, e.g. ["deu", "eng"]. The plugin names languages with
/// three-letter ISO 639-2 codes ("deu", "eng"); two-letter and bibliographic spellings
/// ("de", "en", "ger", "fre") are accepted and mapped to them.
/// </summary>
public static class AudioLanguageList
{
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
            .Select(LanguageCode.Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return wanted.Count == 0 || wanted.Contains(LanguageCode.Normalize(string.IsNullOrWhiteSpace(language) ? "und" : language));
    }
}
