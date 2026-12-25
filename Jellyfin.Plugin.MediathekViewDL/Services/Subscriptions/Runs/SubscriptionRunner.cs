using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <inheritdoc cref="ISubscriptionRunner" />
public sealed class SubscriptionRunner : ISubscriptionRunner, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ISubscriptionRunRepository _repository;
    private readonly ILogger<SubscriptionRunner> _logger;

#pragma warning disable CA2213 // A run can still start or end after the service was disposed, and none of the two has a handle to free
    // Two runs at once would search and look into videos at the same time, and could plan the same file.
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
#pragma warning restore CA2213

    private readonly Lock _lock = new();
    private readonly List<ActiveRun> _runs = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="SubscriptionRunner"/> class.
    /// </summary>
    /// <param name="scopeFactory">Creates the services of a run.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="repository">Keeps the runs that have ended.</param>
    /// <param name="logger">The logger.</param>
    public SubscriptionRunner(IServiceScopeFactory scopeFactory, IConfigurationProvider configurationProvider, ISubscriptionRunRepository repository, ILogger<SubscriptionRunner> logger)
    {
        _scopeFactory = scopeFactory;
        _configurationProvider = configurationProvider;
        _repository = repository;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<SubscriptionRun> RunAsync(Subscription subscription, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        while (true)
        {
            ActiveRun? other;
            ActiveRun own;
            lock (_lock)
            {
                other = FindActive(subscription.Id);
                own = other ?? Begin(subscription, progress, run => ExecuteAsync(run, () => subscription));
            }

            if (other is null)
            {
                using (cancellationToken.Register(own.Abandon))
                {
                    await own.Task.ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return own.Run;
            }

            // Somebody else started it. Whoever does not want to wait any more does not end it.
            await other.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!other.IsAbandoned)
            {
                return other.Run;
            }
        }
    }

    /// <inheritdoc />
    public SubscriptionRun Start(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        lock (_lock)
        {
            return (FindActive(subscription.Id) ?? Begin(subscription, null, ExecuteInBackgroundAsync)).Run;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SubscriptionRun> GetRuns()
    {
        lock (_lock)
        {
            return _runs.Select(known => known.Run).Reverse().ToList();
        }
    }

    /// <inheritdoc />
    public bool Cancel(Guid id)
    {
        lock (_lock)
        {
            if (_runs.Find(known => known.Run.Id == id && known.Run.IsActive) is not { } found)
            {
                return false;
            }

            found.Cancel();
            return true;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _shutdown.Cancel();

    private ActiveRun? FindActive(Guid subscriptionId) => _runs.Find(known => known.Run.SubscriptionId == subscriptionId && known.Run.IsActive);

    // Only while the lock is held.
    private ActiveRun Begin(Subscription subscription, IProgress<double>? progress, Func<ActiveRun, Task> execute)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);

        // It lines up right here. In its own task a later run could be faster and overtake it.
        var added = new ActiveRun(new SubscriptionRun(subscription.Id, subscription.Name) { Listener = progress }, cancellation, _turn.WaitAsync(cancellation.Token));
        _runs.Add(added);
        added.Task = Task.Run(() => execute(added));
        return added;
    }

    /// <summary>
    /// Waits for its turn and processes the subscription. Never throws: whoever started it looks at the run.
    /// </summary>
    /// <param name="known">The run.</param>
    /// <param name="getSubscription">Gets the subscription, or null if there is none any more.</param>
    /// <returns>The subscription, or null if it was not processed.</returns>
    private async Task<Subscription?> ExecuteAsync(ActiveRun known, Func<Subscription?> getSubscription)
    {
        var (run, cancellationToken) = (known.Run, known.Cancellation.Token);
        try
        {
            await known.Turn.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            run.End(RunStatus.Cancelled);
            Forget(known);
            return null;
        }

        Subscription? subscription = null;
        var hasStarted = false;
        try
        {
            // It can have had its turn at once and still have been ended before it got here.
            subscription = getSubscription();
            if (subscription is null || cancellationToken.IsCancellationRequested)
            {
                run.End(RunStatus.Cancelled);
                Forget(known);
                return null;
            }

            hasStarted = true;
            run.Start();
            _logger.LogInformation("Processing subscription: {SubscriptionName}", subscription.Name);
            var scope = _scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var processor = scope.ServiceProvider.GetRequiredService<ISubscriptionProcessor>();
                await processor.ProcessSubscriptionAsync(subscription, run, cancellationToken).ConfigureAwait(false);
            }

            run.End(RunStatus.Finished);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Processing subscription '{SubscriptionName}' was cancelled.", run.SubscriptionName);
            run.End(RunStatus.Cancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Processing subscription '{SubscriptionName}' failed.", run.SubscriptionName);
            run.End(RunStatus.Failed, ex);
        }
        finally
        {
            _turn.Release();
            if (hasStarted)
            {
                await SaveAsync(known).ConfigureAwait(false);
            }
        }

        // Also if it ended early: it can have found something by then.
        return subscription;
    }

    /// <summary>
    /// Runs a subscription nobody waits for, and saves when it found something new.
    /// </summary>
    /// <remarks>
    /// It can take minutes until it has its turn, and then again until it ends. Saving the settings meanwhile replaces the whole
    /// configuration, so both times the subscription is the one of now.
    /// </remarks>
    private async Task ExecuteInBackgroundAsync(ActiveRun known)
    {
        var id = known.Run.SubscriptionId;
        var processed = await ExecuteAsync(known, () => Find(_configurationProvider.ConfigurationOrNull)).ConfigureAwait(false);
        if (processed is null || !known.Run.HasNews)
        {
            return;
        }

        try
        {
            var configuration = _configurationProvider.ConfigurationOrNull;
            if (Find(configuration) is { } current)
            {
                current.LastDownloadedTimestamp = processed.LastDownloadedTimestamp;
                _configurationProvider.TryUpdate(configuration!);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the time of the last download of subscription '{SubscriptionName}'.", processed.Name);
        }

        Subscription? Find(PluginConfiguration? configuration) => configuration?.Subscriptions.ToList().Find(subscription => subscription.Id == id);
    }

    /// <summary>
    /// Moves a run that has ended to the database. Until then it is still listed here.
    /// </summary>
    private async Task SaveAsync(ActiveRun known)
    {
        try
        {
            await _repository.AddAsync(known.Run).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the run of subscription '{SubscriptionName}'. It is missing in the list of runs.", known.Run.SubscriptionName);
        }

        Forget(known);
    }

    // One that never had its turn has nothing to show, and is not saved either.
    private void Forget(ActiveRun known)
    {
        lock (_lock)
        {
            _runs.Remove(known);
            known.Release();
        }
    }

    private sealed class ActiveRun(SubscriptionRun run, CancellationTokenSource cancellation, Task turn)
    {
        private readonly List<Task> _cancelling = [];
        private bool _isReleased;

        public SubscriptionRun Run { get; } = run;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        // Done as soon as it is its turn.
        public Task Turn { get; } = turn;

        public Task Task { get; set; } = Task.CompletedTask;

        public bool IsAbandoned { get; private set; }

        /// <summary>
        /// Ends it in the background: whoever waits for the token would otherwise go on right here, with the lock.
        /// </summary>
        public void Cancel()
        {
            lock (_cancelling)
            {
                if (!_isReleased)
                {
                    _cancelling.Add(Cancellation.CancelAsync());
                }
            }
        }

        /// <summary>
        /// Frees the token, but not before everybody who waits for it knows that it was cancelled.
        /// </summary>
        public void Release()
        {
            lock (_cancelling)
            {
                _isReleased = true;
                _ = Task.WhenAll(_cancelling).ContinueWith(_ => Cancellation.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        /// <summary>
        /// Ends it because the one who waits for it has gone, not because nobody wants it.
        /// </summary>
        public void Abandon()
        {
            IsAbandoned = true;
            Cancel();
        }
    }
}
