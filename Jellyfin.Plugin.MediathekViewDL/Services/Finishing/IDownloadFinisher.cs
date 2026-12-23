using System;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Finishing;

/// <summary>
/// Everything that follows after the files of a job were downloaded, in a fixed order: the NFO file, the
/// download history and the library scan.
/// </summary>
public interface IDownloadFinisher
{
    /// <summary>
    /// Finishes a job. Also needed for a job that failed or was cancelled: some of its files can be there.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="result">What came of its files.</param>
    /// <param name="subscriptionId">The subscription, or null for a manual download.</param>
    /// <returns>Whether the job is complete now.</returns>
    Task<FinishResult> FinishAsync(DownloadJob job, DownloadJobResult result, Guid? subscriptionId);

    /// <summary>
    /// Queues a library scan, if there are new files since the last one and the user wants it. To be called
    /// once no download is waiting or running any more.
    /// </summary>
    void ScanLibrary();
}
