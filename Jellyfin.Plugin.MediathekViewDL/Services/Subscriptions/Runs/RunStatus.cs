namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// How far a run is.
/// </summary>
public enum RunStatus
{
    /// <summary>
    /// It waits for another run to end.
    /// </summary>
    Queued,

    /// <summary>
    /// It is running.
    /// </summary>
    Running,

    /// <summary>
    /// It looked at everything. Single entries can have failed.
    /// </summary>
    Finished,

    /// <summary>
    /// It ended early because of an error.
    /// </summary>
    Failed,

    /// <summary>
    /// The user or the server ended it.
    /// </summary>
    Cancelled,
}
