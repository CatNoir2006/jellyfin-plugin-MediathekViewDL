using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// Keeps programmes with the same title apart. They would be saved as the same file, and only the first one would ever arrive:
/// the others would count as downloaded, because the file is there.
/// </summary>
public interface ISameTitleResolver
{
    /// <summary>
    /// Adds the date of the broadcast to the title if another programme already has the name, and the number of the programme if
    /// that is not enough.
    /// </summary>
    /// <param name="versions">The versions of a programme.</param>
    /// <param name="context">Who wants the download.</param>
    /// <param name="taken">The names given so far, whose files are not there yet. The new one is added.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The versions, with another title if necessary. Null if they have to wait, because a file with the name is still
    /// loading or cannot be read now.</returns>
    Task<IReadOnlyList<PlannedVersion>?> ResolveAsync(IReadOnlyList<PlannedVersion> versions, DownloadContext context, IDictionary<string, Programme> taken, CancellationToken cancellationToken);
}
