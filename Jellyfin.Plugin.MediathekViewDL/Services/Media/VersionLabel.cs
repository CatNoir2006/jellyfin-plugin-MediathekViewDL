using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Tells the versions of an episode or film apart where only their title is shown.
/// </summary>
public static class VersionLabel
{
    private static readonly Lazy<Dictionary<string, string>> _languages = new(ReadLanguages);

    /// <summary>
    /// Adds what the version is to its title.
    /// </summary>
    /// <param name="plan">The version.</param>
    /// <returns>"Title" for the normal German version, otherwise e.g. "Title (Französisch, Audiodeskription)".</returns>
    public static string AddTo(DownloadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var labels = new[]
        {
            plan.Language == "deu" ? null : GetLanguage(plan.Language),
            AudioTrackTitle.For(plan.ToVideoInfo()),
            plan.HasSignLanguage ? "Gebärdensprache" : null,
        }.OfType<string>().Where(label => !plan.Title.Contains($"({label})", StringComparison.OrdinalIgnoreCase)).ToList(); // the original title can name it, too
        return labels.Count == 0 ? plan.Title : $"{plan.Title} ({string.Join(", ", labels)})";
    }

    private static string GetLanguage(string code) => _languages.Value.GetValueOrDefault(code, code == "und" ? "Originalversion" : code);

    private static Dictionary<string, string> ReadLanguages()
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
