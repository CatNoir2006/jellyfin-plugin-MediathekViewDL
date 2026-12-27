using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;

/// <summary>
/// Remembers since when a broadcaster does not answer, also after a restart of the server.
/// </summary>
public interface IOutageLog
{
    /// <summary>
    /// Gets since when a broadcaster does not answer.
    /// </summary>
    /// <param name="broadcaster">The broadcaster.</param>
    /// <returns>The time, or null if it answered the last time.</returns>
    DateTimeOffset? GetStart(string broadcaster);

    /// <summary>
    /// Notes since when a broadcaster does not answer.
    /// </summary>
    /// <param name="broadcaster">The broadcaster.</param>
    /// <param name="start">The time, or null if it answers.</param>
    void SetStart(string broadcaster, DateTimeOffset? start);
}
