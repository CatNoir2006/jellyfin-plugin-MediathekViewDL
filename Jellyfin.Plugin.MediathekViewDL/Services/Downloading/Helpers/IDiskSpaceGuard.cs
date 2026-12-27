using System.Threading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Keeps the configured minimum of disk space free.
/// </summary>
public interface IDiskSpaceGuard
{
    /// <summary>
    /// Checks whether there is room for a download.
    /// </summary>
    /// <param name="item">The file to download.</param>
    /// <param name="size">Its size in bytes, if known.</param>
    /// <returns>What is missing, in words for the user, or null if there is enough space, or if it is unknown and the user allows that.</returns>
    string? FindShortage(DownloadItem item, long? size);

    /// <summary>
    /// Watches the disk space while a file is downloaded.
    /// </summary>
    /// <param name="item">The file.</param>
    /// <param name="cancellationToken">The cancellation token of the download.</param>
    /// <returns>The watch, whose token is cancelled when the space runs out.</returns>
    DiskSpaceWatch Watch(DownloadItem item, CancellationToken cancellationToken);
}
