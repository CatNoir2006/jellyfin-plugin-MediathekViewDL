using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// Gets the versions of arte programmes from arte itself. One entry in MediathekView is enough to find them all.
/// </summary>
public interface IArteVersionFinder : IVersionFinder
{
    /// <summary>
    /// Adds the subtitles to a version of <see cref="IVersionFinder.CompleteAsync"/>. Only for those that are downloaded, as it takes
    /// further requests.
    /// </summary>
    /// <param name="entry">The version.</param>
    /// <param name="languages">The 3-letter ISO codes of the wanted languages, or null for all.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The version with its subtitles, German ones first, or null if they could not be read. Any other entry is returned
    /// as it is.</returns>
    Task<ResultItemDto?> AddSubtitlesAsync(ResultItemDto entry, IReadOnlySet<string>? languages, CancellationToken cancellationToken);
}
