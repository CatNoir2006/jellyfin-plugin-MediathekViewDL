using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// Runs subscriptions, one after another. The runs that have ended are in the database, see <see cref="ISubscriptionRunRepository"/>.
/// </summary>
public interface ISubscriptionRunner
{
    /// <summary>
    /// Runs a subscription and waits for it. The caller has to save the configuration, it notes when something new was found.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="progress">Gets the progress, 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The run, or the one of this subscription that had not ended yet. An error does not throw, it is in there. So is
    /// that the user ended this run only.</returns>
    /// <exception cref="OperationCanceledException">The caller cancelled it.</exception>
    Task<SubscriptionRun> RunAsync(Subscription subscription, IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Runs a subscription in the background.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The new run, or the one that has not ended yet.</returns>
    SubscriptionRun Start(Subscription subscription);

    /// <summary>
    /// Gets the runs that wait, go on or are not saved yet.
    /// </summary>
    /// <returns>The runs, newest first.</returns>
    IReadOnlyList<SubscriptionRun> GetRuns();

    /// <summary>
    /// Ends a run.
    /// </summary>
    /// <param name="id">The identifier of the run.</param>
    /// <returns>False if there is no such run, or if it has already ended.</returns>
    bool Cancel(Guid id);
}
