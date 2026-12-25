using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <summary>
/// Finds out what already exists. It only looks: whether something is logged or added to the history is up to
/// the caller.
/// </summary>
public interface IDuplicateFinder
{
    /// <summary>
    /// Reads the files of a subscription.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The episodes in its folder, or null if the subscription does not look there.</returns>
    LocalEpisodeCache? ScanLibrary(Subscription subscription);

    /// <summary>
    /// Checks the planned versions of an episode or film.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="subscription">The subscription.</param>
    /// <param name="library">The result of <see cref="ScanLibrary"/>.</param>
    /// <param name="honorHistory">Whether what was processed before counts as existing.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The missing and the existing versions.</returns>
    Task<DuplicateCheck> FindAsync(GroupPlan plan, Subscription subscription, LocalEpisodeCache? library, bool honorHistory, CancellationToken cancellationToken);

    /// <summary>
    /// Tells whether a subscription processed an entry before.
    /// </summary>
    /// <param name="entry">The MediathekView entry.</param>
    /// <param name="subscriptionId">The ID of the subscription.</param>
    /// <returns>True if the history has it.</returns>
    Task<bool> IsInHistoryAsync(ResultItemDto entry, Guid subscriptionId);
}
