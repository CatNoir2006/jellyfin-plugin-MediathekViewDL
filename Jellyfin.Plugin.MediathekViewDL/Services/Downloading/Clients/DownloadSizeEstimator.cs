using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <inheritdoc />
/// <remarks>
/// A stream has no size, but most playlists name the data rate of every variant. The average rate of arte is
/// exact, the peak rate of ORF is 7 % off. SRF and WDR name none, their streams have no estimate.
/// </remarks>
public partial class DownloadSizeEstimator : IDownloadSizeEstimator
{
    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _httpClient;
    private readonly ILogger<DownloadSizeEstimator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadSizeEstimator"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public DownloadSizeEstimator(HttpClient httpClient, ILogger<DownloadSizeEstimator> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<long?> EstimateAsync(string url, TimeSpan? duration, CancellationToken cancellationToken)
    {
        try
        {
            if (!HlsLiveStreamDetector.IsHlsUrl(url))
            {
                return await GetFileSizeAsync(url, cancellationToken).ConfigureAwait(false);
            }

            if (duration is not { TotalSeconds: > 0 } length)
            {
                return null;
            }

            var playlist = await HlsPlaylist.ReadAsync(_httpClient, new Uri(url), _logger, cancellationToken).ConfigureAwait(false);
            return playlist is null ? null : GetBitsPerSecond(playlist) * (long)length.TotalSeconds / 8;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not find out the size of '{Url}'.", url);
            return null;
        }
    }

    // ffmpeg takes the best variant.
    private static long? GetBitsPerSecond(string playlist) => playlist
        .Split('\n')
        .Where(line => line.StartsWith(HlsPlaylist.VariantTag, StringComparison.Ordinal))
        .Select(line => (Peak: ReadRate(PeakRate().Match(line)), Average: ReadRate(AverageRate().Match(line))))
        .OrderByDescending(rates => rates.Peak)
        .Select(rates => rates.Average ?? rates.Peak)
        .FirstOrDefault();

    private static long? ReadRate(Match match) =>
        long.TryParse(match.Groups["rate"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var rate) && rate > 0 ? rate : null;

    [GeneratedRegex(@"[:,]BANDWIDTH=(?<rate>\d+)")]
    private static partial Regex PeakRate();

    [GeneratedRegex(@"[:,]AVERAGE-BANDWIDTH=(?<rate>\d+)")]
    private static partial Regex AverageRate();

    private async Task<long?> GetFileSizeAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var size ? size : null;
    }
}
