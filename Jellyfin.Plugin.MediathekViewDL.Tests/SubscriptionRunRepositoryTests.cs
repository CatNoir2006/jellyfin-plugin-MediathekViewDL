using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediathekView.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Runs against a real database.
/// </summary>
public sealed class SubscriptionRunRepositoryTests : IDisposable
{
    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly HistoryDatabase _database = new();
    private readonly DbSubscriptionRunRepository _repository;

    public SubscriptionRunRepositoryTests()
    {
        using var context = _database.CreateDbContext();
        context.Database.Migrate();
        _repository = new DbSubscriptionRunRepository(_database);
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task FindAsync_ShouldTellEverythingAboutARun()
    {
        // Arrange
        var run = CreateRun(_subscriptionId, warning: "Die Suche ist fehlgeschlagen", notes: Enumerable.Range(1, 300).Select(i => (i % 3 == 0 ? RunOutcome.New : RunOutcome.Existing, $"Folge {i}")).ToArray());

        // Act
        await _repository.AddAsync(run);
        var found = await _repository.FindAsync(run.Id);

        // Assert
        Assert.NotNull(found);
        Assert.Equal((run.SubscriptionId, "Karambolage", RunStatus.Finished, "Die Suche ist fehlgeschlagen"), (found.SubscriptionId, found.SubscriptionName, found.Status, found.ErrorMessage));
        Assert.Equal((run.StartedAt.UtcDateTime, run.EndedAt!.Value.UtcDateTime, DateTimeKind.Utc), (found.StartedAt, found.EndedAt, found.StartedAt.Kind));
        Assert.Equal((300, 100, 0, 0, 0, 200), (found.Total, found.New, found.Failed, found.Waiting, found.Skipped, found.Existing));
        Assert.Equal(
            run.GetLog(),
            found.Entries.Select(entry => new RunLogEntry(entry.Outcome, entry.Episode, entry.Title, entry.Version, entry.Text, entry.Channel, entry.BroadcastAt, entry.WebsiteUrl)));
        Assert.Null(await _repository.FindAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AddAsync_ShouldOnlyKeepTheWholeLog_OfTheLastRun()
    {
        // Arrange
        var other = CreateRun(Guid.NewGuid(), notes: (RunOutcome.Existing, "Andere"));
        await _repository.AddAsync(other);

        // Act
        for (var i = 1; i <= 3; i++)
        {
            await _repository.AddAsync(CreateRun(_subscriptionId, daysAgo: 4 - i, notes: [(RunOutcome.New, $"Neu {i}"), (RunOutcome.Failed, "Kaputt"), (RunOutcome.Waiting, "Später"), (RunOutcome.Existing, "Alt"), (RunOutcome.Skipped, "Falsch")]));
        }

        // Assert: the numbers stay
        var runs = await _repository.GetAllAsync(_subscriptionId);
        Assert.Equal(["Neu 3, Kaputt, Später, Alt, Falsch", "Neu 2, Kaputt, Später", "Neu 1, Kaputt, Später"], await Task.WhenAll(runs.Select(run => GetTitlesAsync(run.Id))));
        Assert.All(runs, run => Assert.Equal((1, 1, 1, 1, 1), (run.New, run.Failed, run.Waiting, run.Existing, run.Skipped)));
        Assert.Equal("Andere", await GetTitlesAsync(other.Id));
    }

    [Theory]
    [InlineData(RunStatus.Cancelled, false)]
    [InlineData(RunStatus.Failed, false)]
    [InlineData(RunStatus.Finished, true)] // MediathekView could not be reached
    public async Task AddAsync_ShouldKeepTheLastCompleteLog_WhenTheNextRunDoesNotSeeEverything(RunStatus status, bool isSearchIncomplete)
    {
        // Arrange
        var complete = CreateRun(_subscriptionId, daysAgo: 2, notes: (RunOutcome.Existing, "Alt"));
        await _repository.AddAsync(complete);

        // Act
        await _repository.AddAsync(CreateRun(_subscriptionId, daysAgo: 1, status, isSearchIncomplete ? "Die Suche ist fehlgeschlagen" : null, isSearchIncomplete, (RunOutcome.Existing, "Anfang")));
        var kept = await GetTitlesAsync(complete.Id);
        await _repository.AddAsync(CreateRun(_subscriptionId));

        // Assert: until the next complete one
        Assert.Equal(("Alt", string.Empty), (kept, await GetTitlesAsync(complete.Id)));
    }

    [Fact]
    public async Task AddAsync_ShouldRemoveRuns_After90Days()
    {
        // Arrange: also those of other subscriptions, one of them can be deleted by now
        var recent = CreateRun(_subscriptionId, daysAgo: 89, notes: (RunOutcome.New, "Neu"));
        await _repository.AddAsync(CreateRun(_subscriptionId, daysAgo: 91, notes: (RunOutcome.New, "Neu")));
        await _repository.AddAsync(CreateRun(Guid.NewGuid(), daysAgo: 91, notes: (RunOutcome.New, "Neu")));
        await _repository.AddAsync(recent);

        // Act
        var last = CreateRun(_subscriptionId);
        await _repository.AddAsync(last);

        // Assert
        using var context = _database.CreateDbContext();
        Assert.Equal([last.Id, recent.Id], await context.Runs.OrderByDescending(run => run.StartedAt).Select(run => run.Id).ToListAsync());
        Assert.Equal(recent.Id, (await context.RunEntries.SingleAsync()).RunId);
    }

    [Fact]
    public async Task GetLatestAsync_ShouldHaveOneRunOfEverySubscription()
    {
        // Arrange
        var (rare, often) = (CreateRun(Guid.NewGuid(), daysAgo: 5), CreateRun(_subscriptionId, daysAgo: 1));
        await _repository.AddAsync(rare);
        await _repository.AddAsync(CreateRun(_subscriptionId, daysAgo: 2));
        await _repository.AddAsync(often);

        // Act
        var latest = await _repository.GetLatestAsync();

        // Assert
        Assert.Equal([often.Id, rare.Id], latest.Select(run => run.Id));
    }

    private async Task<string> GetTitlesAsync(Guid id) => string.Join(", ", (await _repository.FindAsync(id))!.Entries.Select(entry => entry.Title));

    private static SubscriptionRun CreateRun(Guid subscriptionId, int daysAgo = 0, RunStatus status = RunStatus.Finished, string? warning = null, bool isSearchIncomplete = false, params (RunOutcome Outcome, string Title)[] notes)
    {
        var run = new SubscriptionRun(subscriptionId, "Karambolage");
        run.Start(DateTimeOffset.UtcNow.AddDays(-daysAgo));
        if (warning is not null)
        {
            run.Warn(warning, isSearchIncomplete);
        }

        foreach (var (outcome, title) in notes)
        {
            run.Note(outcome, new ResultItemDto { Id = title, Channel = "ARTE.DE", Topic = "Karambolage", Title = title, Description = string.Empty, Timestamp = new DateTimeOffset(2026, 12, 24, 19, 15, 0, TimeSpan.Zero), WebsiteUrl = string.Empty, VideoUrls = [], SubtitleUrls = [], ExternalIds = [] }, $"Grund für {title}");
        }

        run.End(status);
        return run;
    }
}
