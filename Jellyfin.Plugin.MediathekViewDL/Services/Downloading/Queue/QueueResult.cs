namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;

/// <summary>
/// What became of a job that shall be queued.
/// </summary>
public enum QueueResult
{
    /// <summary>
    /// It is in the queue now.
    /// </summary>
    Queued,

    /// <summary>
    /// The same job still is in the queue.
    /// </summary>
    AlreadyQueued,

    /// <summary>
    /// It is in the queue, but another entry already loads the same file. It is only needed if that one fails.
    /// </summary>
    QueuedAsFallback,

    /// <summary>
    /// The queue has a video in another language with the same file name.
    /// </summary>
    NameTaken,
}
