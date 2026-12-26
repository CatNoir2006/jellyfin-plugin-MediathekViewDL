using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Handles database migrations securely and efficiently.
/// </summary>
public class DatabaseMigrator : IDisposable
{
    private readonly IDbContextFactory<MediathekViewDlDbContext> _contextFactory;
    private readonly ILogger<DatabaseMigrator> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _migrated;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DatabaseMigrator"/> class.
    /// </summary>
    /// <param name="contextFactory">The factory for the database context.</param>
    /// <param name="logger">The logger.</param>
    public DatabaseMigrator(IDbContextFactory<MediathekViewDlDbContext> contextFactory, ILogger<DatabaseMigrator> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Ensures that the database is migrated.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public async Task EnsureMigratedAsync()
    {
        if (_migrated)
        {
            return;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_migrated)
            {
                return;
            }

            using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            if ((await context.Database.GetPendingMigrationsAsync().ConfigureAwait(false)).Any())
            {
                await PrepareAsync(context).ConfigureAwait(false);
                await context.Database.MigrateAsync().ConfigureAwait(false);
            }

            // Otherwise a download that is written down would block everybody who reads. EF Core only sets it for a new database, and
            // a copy the user went back to has lost it.
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = 'wal'").ConfigureAwait(false);

            _migrated = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task PrepareAsync(MediathekViewDlDbContext context)
    {
        // EF Core creates a new database itself.
        if (!File.Exists(context.Database.GetDbConnection().DataSource))
        {
            return;
        }

        // If the server was stopped in the middle of a migration, its lock stays, and EF Core would wait for ever, and the server
        // with it. Nobody else uses this database. First of all, so that the copy does not have it either.
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"__EFMigrationsLock\"").ConfigureAwait(false);
        await BackUpAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the database before its structure changes. An earlier version of the plugin cannot read the new one, and without
    /// the history every subscription would download everything again.
    /// </summary>
    private async Task BackUpAsync(MediathekViewDlDbContext context)
    {
        var path = context.Database.GetDbConnection().DataSource;
        var applied = (await context.Database.GetAppliedMigrationsAsync().ConfigureAwait(false)).LastOrDefault();
        if (applied is null)
        {
            return;
        }

        // An older copy is overwritten: the user can have gone back to it in between. And never half a copy under this name.
        var backup = $"{path}.{applied}.bak";
        var unfinished = $"{backup}.tmp";
        try
        {
            File.Delete(unfinished);
            await context.Database.ExecuteSqlAsync($"VACUUM INTO {unfinished}").ConfigureAwait(false);
            File.Move(unfinished, backup, overwrite: true);
            _logger.LogInformation("Copied the database to '{Path}' before changing its structure.", backup);
        }
        catch (Exception ex)
        {
            // The change itself either succeeds completely or not at all.
            _logger.LogError(ex, "There is NO copy of the database: it could not be saved as '{Path}'. The structure of the database is changed anyway, so there is no way back to the earlier version of the plugin without losing the download history.", backup);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases unmanaged and - optionally - managed resources.
    /// </summary>
    /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _lock.Dispose();
        }

        _disposed = true;
    }
}
