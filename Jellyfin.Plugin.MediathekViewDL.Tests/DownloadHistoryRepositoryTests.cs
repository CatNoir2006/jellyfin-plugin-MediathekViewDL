using Jellyfin.Plugin.MediathekViewDL.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Runs against a real database in the memory.
/// </summary>
public sealed class DownloadHistoryRepositoryTests : IDisposable
{
    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ServiceProvider _services;
    private readonly DbDownloadHistoryRepository _repository;

    public DownloadHistoryRepositoryTests()
    {
        _connection.Open();
        _services = new ServiceCollection().AddDbContext<MediathekViewDlDbContext>(options => options.UseSqlite(_connection)).BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<MediathekViewDlDbContext>().Database.EnsureCreated();
        _repository = new DbDownloadHistoryRepository(_services.GetRequiredService<IServiceScopeFactory>());
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task GetRecentHistoryAsync_ShouldOnlyShowItemsWithAFile()
    {
        // Arrange: a replaced item is known, but there is nothing to show
        await _repository.AddAsync("https://arte.tv/film.m3u8", "film", _subscriptionId, "/filme/Film.mkv", "Film", "deu");
        await _repository.AddAsync("https://arte.tv/replaced.mp4", "replaced", _subscriptionId, string.Empty, "Film", "deu");

        // Act
        var shown = await _repository.GetRecentHistoryAsync(1);

        // Assert
        Assert.Equal("film", Assert.Single(shown).ItemId);
        Assert.True(await _repository.ExistsByItemIdAndSubscriptionIdAsync("replaced", _subscriptionId));
        Assert.True(await _repository.ExistsByAnyUrlAndSubscriptionIdAsync(["https://arte.tv/replaced.mp4"], _subscriptionId));
    }
}
