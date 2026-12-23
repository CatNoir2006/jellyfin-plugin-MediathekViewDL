using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// Creates the jobs of subscriptions, manual and advanced downloads.
/// </summary>
public interface IDownloadJobFactory
{
    /// <summary>
    /// Creates the job for a planned version: the addresses, all files, NFO and embedded metadata.
    /// </summary>
    /// <param name="version">The planned version.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The job, or the reason why there is none.</returns>
    Task<JobResult> CreateAsync(PlannedVersion version, JobSettings settings, CancellationToken cancellationToken);
}
