using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Keeps the runs of the subscriptions that have ended.
/// </summary>
public interface ISubscriptionRunRepository
{
    /// <summary>
    /// Saves a run, and removes what is not of interest any more: runs older than 90 days, and in the older ones of the same
    /// subscription everything that needed nothing. The numbers stay.
    /// </summary>
    /// <param name="run">The run. It has to have ended.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    Task AddAsync(SubscriptionRun run);

    /// <summary>
    /// Gets the last run of every subscription.
    /// </summary>
    /// <returns>The runs without their entries, newest first.</returns>
    Task<IReadOnlyList<SubscriptionRunRecord>> GetLatestAsync();

    /// <summary>
    /// Gets all runs of a subscription.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <returns>The runs without their entries, newest first.</returns>
    Task<IReadOnlyList<SubscriptionRunRecord>> GetAllAsync(Guid subscriptionId);

    /// <summary>
    /// Gets a run.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The run with its entries in the order of the decisions, or null if there is no such run.</returns>
    Task<SubscriptionRunRecord?> FindAsync(Guid id);
}
