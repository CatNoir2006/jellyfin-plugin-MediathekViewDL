namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// What a run decided about an entry.
/// </summary>
public enum RunOutcome
{
    /// <summary>
    /// It is new and was put into the download queue.
    /// </summary>
    New,

    /// <summary>
    /// It could not be put into the download queue.
    /// </summary>
    Failed,

    /// <summary>
    /// It is decided in the next run, because something is not known now.
    /// </summary>
    Waiting,

    /// <summary>
    /// The subscription does not want it.
    /// </summary>
    Skipped,

    /// <summary>
    /// It is already there.
    /// </summary>
    Existing,
}
