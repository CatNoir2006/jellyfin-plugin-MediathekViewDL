using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// Asks arte itself, what arte's own player asks.
/// </summary>
public interface IArteClient
{
    /// <summary>
    /// Gets the versions of a programme that can be watched now.
    /// </summary>
    /// <param name="programme">The number of the programme, e.g. "129848-012-A".</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The versions of the German page, followed by those of the French one, or null if there was no answer the plugin can
    /// read. A programme arte does not know has no versions.</returns>
    /// <exception cref="ArteBusyException">arte was asked too often.</exception>
    /// <exception cref="ArteAgeRestrictionException">arte does not show it by day.</exception>
    Task<IReadOnlyList<ArteProgrammeVersion>?> GetVersionsAsync(string programme, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the subtitles of a playlist, with their language and what they are for.
    /// </summary>
    /// <param name="playlistUrl">The address of the playlist, see <see cref="ArteProgrammeVersion.PagePlaylistUrl"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The subtitles, none if there is no such playlist, or null if it could not be read.</returns>
    Task<IReadOnlyList<SubtitleUrlDto>?> GetSubtitlesAsync(string playlistUrl, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the soundtrack a playlist starts with. It is also the one ffmpeg takes.
    /// </summary>
    /// <param name="playlistUrl">The address of the playlist.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer, or null if there was none the plugin can read.</returns>
    Task<ArteSoundtrackAnswer?> GetFirstSoundtrackAsync(string playlistUrl, CancellationToken cancellationToken);
}
