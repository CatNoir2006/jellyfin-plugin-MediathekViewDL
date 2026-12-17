using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// ZDF serves the same video files from two load-balancing hosts, <c>rodlzdf-…</c> and
/// <c>nrodlzdf-…</c>, with identical paths. ZDF's API hands out either one, and MediathekView takes
/// over whatever it got (its own crawler treats both as the same file). When one host no longer has
/// a file, the other one often still does, so a 404 on one host is worth one try on the other before
/// falling back to a lower quality.
/// </summary>
public static class ZdfMirrorHost
{
    private const string RodlPrefix = "rodlzdf-";
    private const string NrodlPrefix = "nrodlzdf-";

    /// <summary>
    /// Builds the same URL on the other ZDF host.
    /// </summary>
    /// <param name="url">The URL to swap the host of.</param>
    /// <param name="mirrorUrl">The URL on the other host, or <c>null</c> if <paramref name="url"/> is not on a ZDF download host.</param>
    /// <returns>True if <paramref name="url"/> is on a ZDF download host and <paramref name="mirrorUrl"/> was built.</returns>
    public static bool TryGetMirrorUrl(string? url, out string? mirrorUrl)
    {
        mirrorUrl = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host;
        string mirrorHost;
        if (host.StartsWith(NrodlPrefix, StringComparison.OrdinalIgnoreCase))
        {
            mirrorHost = RodlPrefix + host[NrodlPrefix.Length..];
        }
        else if (host.StartsWith(RodlPrefix, StringComparison.OrdinalIgnoreCase))
        {
            mirrorHost = NrodlPrefix + host[RodlPrefix.Length..];
        }
        else
        {
            return false;
        }

        // Swap only the host text in place, so the path and query reach the other host byte for
        // byte (rebuilding through UriBuilder could re-escape them).
        var hostIndex = url!.IndexOf("://" + host, StringComparison.OrdinalIgnoreCase);
        if (hostIndex < 0)
        {
            return false;
        }

        var start = hostIndex + 3;
        mirrorUrl = string.Concat(url.AsSpan(0, start), mirrorHost, url.AsSpan(start + host.Length));
        return true;
    }
}
