using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Broadcasters.Api.Ard;

/// <summary>
/// Reads the programme from the address of its page in the ARD Mediathek.
/// </summary>
/// <remarks>
/// The last part of the address is the ID of the page, "crid://mdr.de/sendung/282040/500253-480008" in Base64. A version can have
/// a page of its own, ".../audiodeskription". It names the same versions, only the title is another one.
/// </remarks>
public static partial class ArdPageUrl
{
    /// <summary>
    /// Gets the ID of the main page of a programme. It is the same for all versions that belong to one page.
    /// </summary>
    /// <param name="url">The address of the page.</param>
    /// <returns>The ID, or null if it is no page of a video in the ARD Mediathek.</returns>
    public static string? GetProgramme(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith("ardmediathek.de", StringComparison.OrdinalIgnoreCase)
            || VideoPage().Match(uri.AbsolutePath) is not { Success: true } match)
        {
            return null;
        }

        var id = Uri.UnescapeDataString(match.Groups["id"].Value).TrimEnd('=');
        var bytes = new byte[id.Length];
        if (!Convert.TryFromBase64String(id.PadRight((id.Length + 3) / 4 * 4, '='), bytes, out var length))
        {
            return id;
        }

        var name = Encoding.UTF8.GetString(bytes, 0, length);
        var main = PageOfVersion().Replace(name, string.Empty);
        return main == name ? id : Convert.ToBase64String(Encoding.UTF8.GetBytes(main)).TrimEnd('=');
    }

    /// <summary>
    /// Gets the address of the main page of a programme.
    /// </summary>
    /// <param name="programme">The ID of the page.</param>
    /// <returns>The address.</returns>
    public static string GetAddress(string programme) => $"https://www.ardmediathek.de/video/{Uri.EscapeDataString(programme)}";

    // ".../video/<ID>", with the names of the series and the episode in between on some pages
    [GeneratedRegex("^/video/(?:.*/)?(?<id>[^/]{8,})/?$")]
    private static partial Regex VideoPage();

    [GeneratedRegex("(?<=.)/(?:audiodeskription|gebaerdensprache|originalversion|klaresprache)$")]
    private static partial Regex PageOfVersion();
}
