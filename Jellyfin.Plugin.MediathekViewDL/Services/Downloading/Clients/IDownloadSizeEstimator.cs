using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Finds out how large a video will be.
/// </summary>
public interface IDownloadSizeEstimator
{
    /// <summary>
    /// Asks the server for the size of a file, or estimates that of an HLS stream from its data rate.
    /// </summary>
    /// <param name="url">The address of the video.</param>
    /// <param name="duration">The duration, if known. Without it, no estimate for a stream is possible.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The size in bytes, or null if there is no way to tell.</returns>
    Task<long?> EstimateAsync(string url, TimeSpan? duration, CancellationToken cancellationToken);
}
