using System;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Tells the versions of an episode or film apart where only their title is shown.
/// </summary>
public static class VersionLabel
{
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
            plan.Language == "deu" ? null : LanguageName.Get(plan.Language),
            AudioTrackTitle.For(plan.ToVideoInfo()),
            plan.HasSignLanguage ? "Gebärdensprache" : null,
        }.OfType<string>().Where(label => !plan.Title.Contains($"({label})", StringComparison.OrdinalIgnoreCase)).ToList(); // the original title can name it, too
        return labels.Count == 0 ? plan.Title : $"{plan.Title} ({string.Join(", ", labels)})";
    }
}
