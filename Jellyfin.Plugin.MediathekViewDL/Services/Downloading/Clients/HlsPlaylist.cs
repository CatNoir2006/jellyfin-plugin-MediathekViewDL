using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads HLS playlists.
/// </summary>
internal static class HlsPlaylist
{
    /// <summary>
    /// The line in front of every variant of a master playlist.
    /// </summary>
    public const string VariantTag = "#EXT-X-STREAM-INF:";

    private const string Header = "#EXTM3U";

    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Loads a playlist.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="uri">The address.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist, or null if there is none at this address.</returns>
    public static async Task<string?> ReadAsync(HttpClient httpClient, Uri uri, ILogger logger, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogDebug("HLS playlist '{Url}' answered {StatusCode}.", uri, response.StatusCode);
            return null;
        }

        var content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return content.TrimStart().StartsWith(Header, StringComparison.Ordinal) ? content : null;
    }
}
