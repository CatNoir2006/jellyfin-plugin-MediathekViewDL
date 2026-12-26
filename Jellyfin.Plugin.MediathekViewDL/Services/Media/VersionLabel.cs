using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Tells the versions of an episode or film apart where only their title is shown.
/// </summary>
public static class VersionLabel
{
    private const string German = "Deutsch";

    /// <summary>
    /// Adds what the version is to its title.
    /// </summary>
    /// <param name="plan">The version.</param>
    /// <returns>"Title" for the normal German version, otherwise e.g. "Title (Französisch, Audiodeskription)".</returns>
    public static string AddTo(DownloadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        // The original title can name it, too.
        var labels = GetLabels(plan).Where(label => label != German && !plan.Title.Contains($"({label})", StringComparison.OrdinalIgnoreCase)).ToList();
        return labels.Count == 0 ? plan.Title : $"{plan.Title} ({string.Join(", ", labels)})";
    }

    /// <summary>
    /// Tells what the version is, where its title is already known.
    /// </summary>
    /// <param name="plan">The version.</param>
    /// <returns>E.g. "Deutsch" or "Französisch, Audiodeskription".</returns>
    public static string Get(DownloadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return string.Join(", ", GetLabels(plan));
    }

    private static IEnumerable<string> GetLabels(DownloadPlan plan) => new[]
    {
        plan.Language == "deu" ? German : LanguageName.Get(plan.Language),
        AudioTrackTitle.For(plan.ToVideoInfo()),
        plan.HasSignLanguage ? "Gebärdensprache" : null,
    }.OfType<string>();
}
