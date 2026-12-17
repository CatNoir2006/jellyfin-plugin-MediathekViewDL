using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Tells a finished HLS recording apart from a live stream, which has no end and would keep a
/// download running for as long as the broadcaster keeps streaming.
/// </summary>
public interface IHlsLiveStreamDetector
{
    /// <summary>
    /// Checks whether <paramref name="url"/> is an HLS live stream.
    /// </summary>
    /// <param name="url">The media URL that is about to be downloaded.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// True only when the URL is an HLS playlist that is known to have no end. Anything that is not
    /// an HLS playlist, and any playlist that could not be read, counts as not live, so a failed
    /// check never stops a download that would otherwise have worked.
    /// </returns>
    Task<bool> IsLiveStreamAsync(string url, CancellationToken cancellationToken);
}
