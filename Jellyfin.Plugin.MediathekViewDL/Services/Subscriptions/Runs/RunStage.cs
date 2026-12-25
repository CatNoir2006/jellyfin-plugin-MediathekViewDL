namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// What a run is doing.
/// </summary>
public enum RunStage
{
    /// <summary>
    /// It searches MediathekView.
    /// </summary>
    Searching,

    /// <summary>
    /// It asks the broadcasters for what MediathekView does not tell.
    /// </summary>
    Asking,

    /// <summary>
    /// It checks one episode or film after another and queues what is missing.
    /// </summary>
    Checking,
}
