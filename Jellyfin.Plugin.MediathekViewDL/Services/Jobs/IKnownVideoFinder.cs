using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// Finds the video of an episode or film that a subscription already has.
/// </summary>
public interface IKnownVideoFinder
{
    /// <summary>
    /// Finds the video that further versions have to go by, if it was saved under another name than it would be today. That
    /// happens if only the French page of arte was listed then.
    /// </summary>
    /// <param name="check">What the subscription is missing.</param>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The path of the main video. There does not have to be one: next to "Titel.fra.mkv" it would be "Titel.mkv". Null if
    /// everything goes by its name of today.</returns>
    Task<string?> FindAsync(DuplicateCheck check, Guid subscriptionId, CancellationToken cancellationToken);
}
