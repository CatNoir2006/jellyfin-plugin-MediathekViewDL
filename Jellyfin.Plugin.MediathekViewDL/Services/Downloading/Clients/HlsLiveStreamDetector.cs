using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads an HLS playlist to find out whether it is a live stream.
/// </summary>
/// <remarks>
/// A finished HLS recording always ends with <c>#EXT-X-ENDLIST</c> (or declares itself
/// <c>#EXT-X-PLAYLIST-TYPE:VOD</c>); a live playlist never does, because more segments keep coming.
/// MediathekView lists sport and other events days ahead with the broadcaster's live event URL
/// (e.g. <c>wdr-event.ard-mcdn.de/.../master1080p5000.m3u8</c>), and FFmpeg records such a stream
/// without end, blocking the download queue. A master playlist only lists its variants, so the
/// first variant is read instead.
/// </remarks>
public class HlsLiveStreamDetector : IHlsLiveStreamDetector
{
    private const string PlaylistHeader = "#EXTM3U";
    private const string VariantTag = "#EXT-X-STREAM-INF";
    private const string EndListTag = "#EXT-X-ENDLIST";
    private const string VodTypeTag = "#EXT-X-PLAYLIST-TYPE:VOD";

    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _httpClient;
    private readonly ILogger<HlsLiveStreamDetector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HlsLiveStreamDetector"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public HlsLiveStreamDetector(HttpClient httpClient, ILogger<HlsLiveStreamDetector> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Checks whether <paramref name="url"/> points at an HLS playlist, judged by its path alone.
    /// </summary>
    /// <param name="url">The URL to check.</param>
    /// <returns>True if the URL's path ends in <c>.m3u8</c>.</returns>
    public static bool IsHlsUrl(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public async Task<bool> IsLiveStreamAsync(string url, CancellationToken cancellationToken)
    {
        if (!IsHlsUrl(url))
        {
            return false;
        }

        try
        {
            var playlistUri = new Uri(url);
            var playlist = await ReadPlaylistAsync(playlistUri, cancellationToken).ConfigureAwait(false);
            if (playlist is null)
            {
                return false;
            }

            if (playlist.Contains(VariantTag, StringComparison.Ordinal))
            {
                var variantUri = GetFirstVariantUri(playlist, playlistUri);
                if (variantUri is null)
                {
                    return false;
                }

                playlist = await ReadPlaylistAsync(variantUri, cancellationToken).ConfigureAwait(false);
                if (playlist is null)
                {
                    return false;
                }
            }

            return !playlist.Contains(EndListTag, StringComparison.Ordinal)
                && !playlist.Contains(VodTypeTag, StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read HLS playlist '{Url}' to check for a live stream; treating it as a recording.", url);
            return false;
        }
    }

    /// <summary>
    /// Returns the URI of the first variant listed in a master playlist: the first line after a
    /// <c>#EXT-X-STREAM-INF</c> tag that is not itself a tag, resolved against the master's URI.
    /// </summary>
    private static Uri? GetFirstVariantUri(string masterPlaylist, Uri masterUri)
    {
        using var reader = new StringReader(masterPlaylist);
        var afterVariantTag = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.StartsWith(VariantTag, StringComparison.Ordinal))
            {
                afterVariantTag = true;
                continue;
            }

            if (afterVariantTag && line.Length > 0 && !line.StartsWith('#'))
            {
                return Uri.TryCreate(masterUri, line, out var variantUri) ? variantUri : null;
            }
        }

        return null;
    }

    private async Task<string?> ReadPlaylistAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogDebug("HLS playlist '{Url}' answered {StatusCode}; treating it as a recording.", uri, response.StatusCode);
            return null;
        }

        var content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return content.TrimStart().StartsWith(PlaylistHeader, StringComparison.Ordinal) ? content : null;
    }
}
