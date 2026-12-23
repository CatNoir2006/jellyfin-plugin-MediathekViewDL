using System;
using System.Threading;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Watches the disk space during a single download.
/// </summary>
public sealed class DiskSpaceWatch : IDisposable
{
    private readonly CancellationTokenSource _cancellation;
    private readonly Func<string?> _findShortage;
    private readonly Timer _timer;
    private readonly object _lock = new();
    private bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskSpaceWatch"/> class.
    /// </summary>
    /// <param name="findShortage">Tells what is missing, or null if this download can go on. Must not throw.</param>
    /// <param name="interval">The time between two checks.</param>
    /// <param name="cancellationToken">The cancellation token of the download.</param>
    public DiskSpaceWatch(Func<string?> findShortage, TimeSpan interval, CancellationToken cancellationToken)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _findShortage = findShortage;
        _timer = new Timer(_ => Check(), null, interval, interval);
    }

    /// <summary>
    /// Gets the token for the download. It is cancelled when the space runs out.
    /// </summary>
    public CancellationToken Token => _cancellation.Token;

    /// <summary>
    /// Gets what was missing when the download was stopped, or null if it was not.
    /// </summary>
    public string? Shortage { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
        }

        _timer.Dispose();
        _cancellation.Dispose();
    }

    private void Check()
    {
        lock (_lock)
        {
            if (_isDisposed || Shortage is not null)
            {
                return;
            }

            Shortage = _findShortage();
            if (Shortage is not null)
            {
                // Not Cancel(): that would run the rest of the download, and any exception of it, in the timer.
                _ = _cancellation.CancelAsync();
            }
        }
    }
}
