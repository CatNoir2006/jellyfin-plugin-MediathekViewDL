using System;
using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;

/// <summary>
/// Interface for the download queue manager.
/// </summary>
public interface IDownloadQueueManager
{
    /// <summary>
    /// Queues a download job.
    /// </summary>
    /// <param name="job">The job to queue.</param>
    /// <param name="subscriptionId">The optional subscription ID if triggered by an automation.</param>
    /// <returns>Whether it was queued, or why not.</returns>
    QueueResult QueueJob(DownloadJob job, Guid? subscriptionId = null);

    /// <summary>
    /// Tells whether a file is still to be written.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>True if a job that has not ended yet writes it.</returns>
    bool IsPending(string path);

    /// <summary>
    /// Gets the job that is still to write a file.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The last one that was queued, or null if there is none.</returns>
    DownloadJob? FindPending(string path);

    /// <summary>
    /// Holds back the library scan that follows the last download. For whoever queues one job after another: the queue can be empty
    /// in between.
    /// </summary>
    /// <returns>Ends it when it is disposed. A scan that was due by then follows.</returns>
    IDisposable HoldLibraryScan();

    /// <summary>
    /// Cancels a specific download job.
    /// </summary>
    /// <param name="id">The active download ID.</param>
    void CancelJob(Guid id);

    /// <summary>
    /// Cancels all active download jobs.
    /// </summary>
    void CancelAllJobs();

    /// <summary>
    /// Removes all finished, failed or cancelled jobs from the list.
    /// </summary>
    void ClearInactiveJobs();

    /// <summary>
    /// Gets all active downloads (queued, running, processing, failed).
    /// </summary>
    /// <returns>A list of active downloads.</returns>
    IEnumerable<ActiveDownload> GetActiveDownloads();
}
