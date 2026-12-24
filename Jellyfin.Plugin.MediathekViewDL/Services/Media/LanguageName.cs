using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// The German names of languages.
/// </summary>
public static class LanguageName
{
    private static readonly Lazy<Dictionary<string, string>> _names = new(ReadNames);

    /// <summary>
    /// Gets the name of a language.
    /// </summary>
    /// <param name="code">The 3-letter ISO code.</param>
    /// <returns>E.g. "Deutsch", "Originalversion" for "und", or the code itself if it is unknown.</returns>
    public static string Get(string code) => _names.Value.GetValueOrDefault(code, code == "und" ? "Originalversion" : code);

    private static Dictionary<string, string> ReadNames()
    {
        // The names are in the language of the current thread.
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            return CultureInfo.GetCultures(CultureTypes.NeutralCultures)
                .Where(language => language.ThreeLetterISOLanguageName is not ("" or "ivl"))
                .GroupBy(language => language.ThreeLetterISOLanguageName)
                .ToDictionary(same => same.Key, same => same.OrderBy(language => language.Name.Length).First().DisplayName);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }
}
