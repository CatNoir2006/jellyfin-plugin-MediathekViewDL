using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Keeps the runs in the database of the plugin.
/// </summary>
public sealed class DbSubscriptionRunRepository : ISubscriptionRunRepository
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromDays(90);

    private readonly IDbContextFactory<MediathekViewDlDbContext> _contextFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="DbSubscriptionRunRepository"/> class.
    /// </summary>
    /// <param name="contextFactory">The factory for the database context.</param>
    public DbSubscriptionRunRepository(IDbContextFactory<MediathekViewDlDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <inheritdoc />
    public async Task AddAsync(SubscriptionRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        context.Runs.Add(CreateRecord(run));
        await context.SaveChangesAsync().ConfigureAwait(false);

        // One that ended early, or whose search broke off, does not tell what became of all entries.
        var complete = run.IsComplete ? run.Id : await context.Runs
            .Where(other => other.SubscriptionId == run.SubscriptionId && other.IsComplete)
            .OrderByDescending(other => other.StartedAt)
            .Select(other => other.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        await context.RunEntries
            .Where(entry => entry.Run!.SubscriptionId == run.SubscriptionId && entry.RunId != run.Id && entry.RunId != complete && (entry.Outcome == RunOutcome.Skipped || entry.Outcome == RunOutcome.Existing))
            .ExecuteDeleteAsync().ConfigureAwait(false);

        // Their entries go with them.
        var oldest = run.StartedAt.UtcDateTime - _lifetime;
        await context.Runs.Where(other => other.StartedAt < oldest).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubscriptionRunRecord>> GetLatestAsync()
    {
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Runs
            .AsNoTracking()
            .Where(run => !context.Runs.Any(newer => newer.SubscriptionId == run.SubscriptionId && newer.StartedAt > run.StartedAt))
            .OrderByDescending(run => run.StartedAt)
            .ToListAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubscriptionRunRecord>> GetAllAsync(Guid subscriptionId)
    {
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Runs.AsNoTracking().Where(run => run.SubscriptionId == subscriptionId).OrderByDescending(run => run.StartedAt).ToListAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SubscriptionRunRecord?> FindAsync(Guid id)
    {
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Runs.AsNoTracking().Include(run => run.Entries.OrderBy(entry => entry.Id)).FirstOrDefaultAsync(run => run.Id == id).ConfigureAwait(false);
    }

    private static SubscriptionRunRecord CreateRecord(SubscriptionRun run) => new()
    {
        Id = run.Id,
        SubscriptionId = run.SubscriptionId,
        SubscriptionName = run.SubscriptionName,
        Status = run.Status,
        IsComplete = run.IsComplete,
        StartedAt = run.StartedAt.UtcDateTime,
        EndedAt = (run.EndedAt ?? run.StartedAt).UtcDateTime,
        ErrorMessage = run.ErrorMessage,
        Total = run.Total,
        New = run.Count(RunOutcome.New),
        Failed = run.Count(RunOutcome.Failed),
        Waiting = run.Count(RunOutcome.Waiting),
        Skipped = run.Count(RunOutcome.Skipped),
        Existing = run.Count(RunOutcome.Existing),
        Entries = run.GetLog().Select(entry => new SubscriptionRunRecordEntry
        {
            Outcome = entry.Outcome,
            Episode = entry.Episode,
            Title = entry.Title,
            Version = entry.Version,
            Text = entry.Text,
            Channel = entry.Channel,
            BroadcastAt = entry.BroadcastAt.UtcDateTime,
            WebsiteUrl = entry.WebsiteUrl,
        }).ToList(),
    };
}
