using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Removes user-defined fixed text from episode titles, e.g. the " - Die Trödel-Show mit Horst
/// Lichter" that ZDF appends to every "Bares für Rares" title.
/// </summary>
public static class TitleCleanup
{
    private static readonly TimeSpan _regexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Splits the configured text into the parts to remove: one per line, blank lines ignored.
    /// </summary>
    /// <param name="configured">The configured text.</param>
    /// <returns>The parts to remove.</returns>
    public static IReadOnlyList<string> ParseParts(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Array.Empty<string>();
        }

        return configured
            .Split('\n')
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Removes every occurrence of each part (case-insensitive) from the title, together with the
    /// separator that joined it to the rest (" - ", " | ", ": " and the like).
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="configured">The parts to remove, one per line.</param>
    /// <returns>The cleaned title; the original title if nothing would be left or it took too long.</returns>
    public static string RemoveParts(string title, string? configured)
    {
        var parts = ParseParts(configured);
        if (parts.Count == 0 || string.IsNullOrWhiteSpace(title))
        {
            return title;
        }

        try
        {
            return RemoveParts(title, parts);
        }
        catch (RegexMatchTimeoutException)
        {
            // Only the title shown in Jellyfin, not worth losing the whole subscription run.
            return title;
        }
    }

    private static string RemoveParts(string title, IReadOnlyList<string> parts)
    {
        var cleaned = title;
        foreach (var part in parts)
        {
            // Only whole words: "Show" must not take the start of "Showtanz".
            var start = char.IsLetterOrDigit(part[0]) ? @"(?<![\p{L}\p{N}])" : string.Empty;
            var end = char.IsLetterOrDigit(part[^1]) ? @"(?![\p{L}\p{N}])" : string.Empty;
            var pattern = $@"\s*[-–—|:·]?\s*{start}{Regex.Escape(part)}{end}\s*[-–—|:·]?\s*";
            cleaned = Regex.Replace(cleaned, pattern, " - ", RegexOptions.IgnoreCase, _regexTimeout);
        }

        cleaned = Regex.Replace(cleaned, @"(\s*-\s*){2,}", " - ", RegexOptions.None, _regexTimeout);
        cleaned = Regex.Replace(cleaned, @"^[\s\-–—|:·]+|[\s\-–—|:·]+$", string.Empty, RegexOptions.None, _regexTimeout);
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ", RegexOptions.None, _regexTimeout).Trim();

        return string.IsNullOrWhiteSpace(cleaned) ? title : cleaned;
    }
}
