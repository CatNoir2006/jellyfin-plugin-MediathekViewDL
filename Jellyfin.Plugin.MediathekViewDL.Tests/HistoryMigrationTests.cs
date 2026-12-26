using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Takes over the history of an earlier version of the plugin.
/// </summary>
public sealed class HistoryMigrationTests : IDisposable
{
    private const string LastOldMigration = "20260420115434_RemoveQualityCache";

    // This is what EF Core leaves behind when it is stopped in the middle of a migration.
    private const string CreateLock =
        """
        CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" ("Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY, "Timestamp" TEXT NOT NULL);
        INSERT INTO "__EFMigrationsLock" VALUES (1, '2026-12-24 12:00:00+00:00');
        """;

    private static readonly DateTimeOffset _firstTime = new(2026, 12, 1, 8, 0, 0, 123, TimeSpan.Zero);

    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly HistoryDatabase _database = new();
    private readonly Mock<ILogger<DatabaseMigrator>> _loggerMock = new();
    private readonly DatabaseMigrator _migrator;
    private readonly DbDownloadHistoryRepository _repository;
    private int _rows;

    public HistoryMigrationTests()
    {
        _migrator = new DatabaseMigrator(_database, _loggerMock.Object);
        _repository = new DbDownloadHistoryRepository(_database);
        using var context = _database.CreateDbContext();
        context.GetService<IMigrator>().Migrate(LastOldMigration);
    }

    public void Dispose()
    {
        _repository.Dispose();
        _migrator.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task Migration_ShouldMakeOneEpisodeOfEveryEntry()
    {
        // Arrange: a video with its subtitle, its audio description, the same entry of another subscription, and one by hand
        AddRow("https://ard.de/film.mp4", "film", "/filme/Film.mkv", "Film");
        AddRow("https://ard.de/film.vtt", "film", "/filme/Film.vtt", "Film");
        AddRow("https://ard.de/film_ad.mp4", "film-ad", "/filme/Film [AD].deu.mka", "Film");
        AddRow("https://ard.de/film.mp4", "film", "/kopie/Film.strm", "Film", Guid.NewGuid());
        AddRow("https://ard.de/film.mp4", "film", "/hand/Film.mp4", string.Empty, Guid.Empty, "eng");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert: newest first
        var episodes = await _repository.GetRecentAsync(10);
        Assert.Equal(
            [
                "Downloaded https://ard.de/film.mp4 film /hand/Film.mp4 - eng",
                "Downloaded https://ard.de/film.mp4 film /kopie/Film.strm Film deu",
                "Downloaded https://ard.de/film_ad.mp4 film-ad /filme/Film [AD].deu.mka Film deu",
                "Downloaded https://ard.de/film.mp4 film /filme/Film.mkv Film deu, Downloaded https://ard.de/film.vtt film /filme/Film.vtt Film deu",
            ],
            episodes.Select(episode => string.Join(", ", episode.Describe())));
        Assert.Equal(["Video", "Strm", "Audio", "Video", "Subtitle"], episodes.SelectMany(episode => episode.Versions).SelectMany(version => version.Files).Select(file => file.Type.ToString()));
        Assert.Null(episodes[0].SubscriptionId);
        Assert.Equal([_subscriptionId, _subscriptionId], episodes.Skip(2).Select(episode => episode.SubscriptionId));
        Assert.All(episodes, episode => Assert.Null(episode.GroupKey ?? episode.SeriesName ?? episode.Kind?.ToString()));
        Assert.Equal(_firstTime.UtcDateTime, episodes[3].Versions.Single().Files.First().CreatedAt);
    }

    [Fact]
    public async Task Migration_ShouldNotForgetAnything()
    {
        // Arrange: without an entry, without a file, without an address, without both
        AddRow("https://ard.de/a.mp4", string.Empty, "/a.mkv", "A");
        AddRow("https://ard.de/row.mp4", "row 1", "/row.mkv", "Row");
        AddRow("https://ard.de/b.mp4", string.Empty, "/b.mkv", "B");
        AddRow("https://ard.de/c.mp4", "c", string.Empty, "C");
        AddRow(string.Empty, "d", "/d.mkv", "D");
        AddRow(string.Empty, "e", string.Empty, "E");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert
        Assert.True(await _repository.ContainsAsync(_subscriptionId, null, ["https://ard.de/a.mp4"]));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, null, ["https://ard.de/b.mp4"]));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, null, ["https://ard.de/c.mp4"]));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "c", []));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "d", []));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "e", []));
        Assert.False(await _repository.ContainsAsync(_subscriptionId, string.Empty, [string.Empty]));
        Assert.Equal(
            ["Library - d /d.mkv D deu", "Downloaded https://ard.de/b.mp4 - /b.mkv B deu", "Downloaded https://ard.de/row.mp4 row 1 /row.mkv Row deu", "Downloaded https://ard.de/a.mp4 - /a.mkv A deu"],
            (await _repository.GetRecentAsync(10)).SelectMany(episode => episode.Describe()));
        using var context = _database.CreateDbContext();
        Assert.Null(Assert.Single(context.Files, file => file.Url == null).UrlHash);
    }

    [Fact]
    public async Task Migration_ShouldDropRepeatedFiles()
    {
        // Arrange: the same file found in every run, one downloaded twice, and one that was found after its download
        AddRow(string.Empty, "library", "/library.mkv", "A");
        AddRow(string.Empty, "library", "/library.mkv", "A");
        AddRow(string.Empty, "library", "/library.mkv", "A");
        AddRow("https://ard.de/old.mp4", "twice", "/twice.mkv", "B");
        AddRow("https://ard.de/old.mp4", "twice", "/twice.mkv", "B");
        AddRow("https://ard.de/new.mp4", "twice", "/twice.mkv", "B");
        AddRow("https://ard.de/found.mp4", "found", "/found.mkv", "C");
        AddRow(string.Empty, "found", "/found.mkv", "C");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert
        var files = (await _repository.GetRecentAsync(10)).SelectMany(episode => episode.Versions).SelectMany(version => version.Files.OrderByDescending(file => file.Id));
        Assert.Equal(
            [("/found.mkv", "https://ard.de/found.mp4", 6), ("/twice.mkv", "https://ard.de/new.mp4", 5), (null, "https://ard.de/old.mp4", 3), ("/library.mkv", null, 0)],
            files.Select(file => (file.Path, file.Url, (int)(file.CreatedAt - _firstTime.UtcDateTime).TotalMinutes)));

        // The address that is gone still counts
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "new ID", ["https://ard.de/old.mp4"]));
    }

    [Fact]
    public async Task Migration_ShouldPutTheLanguagesOfArteTogether()
    {
        // Arrange: two programmes, the first with a subtitle and an entry that another one was taken instead of
        AddRow("https://manifest-arte.akamaized.net/api/manifest/v1/Generate/46533214/fr/XQ+KS+CHEV1/136819-000-A.m3u8", "arte:136819-000-A:VOF", "/filme/Ente.mkv", "Le canard", language: "fra");
        AddRow("https://manifest-arte.akamaized.net/subtitles.vtt", "arte:136819-000-A:VOF", "/filme/Ente.fra.vtt", "Le canard", language: "fra");
        AddRow("https://manifest-arte.akamaized.net/api/manifest/v1/Generate/46533214/VA/XQ+KS+CHEV1/136819-000-A.m3u8", "entry", "/filme/Ente.deu.default.mka", "Die Ente");
        AddRow("https://arteptweb-a.akamaihd.net/am/ptweb/136000/136800/136819-000-A_EQ_0_VA-STA_1_AMM.mp4", "replaced", string.Empty, string.Empty);
        AddRow("https://arteptweb-a.akamaihd.net/am/ptweb/129000/129800/129848-012-A_EQ_0_VA-STA_1_AMM.mp4", "other", "/filme/Beforeigners.mkv", "Beforeigners");
        AddRow("https://ard.de/136819-000-A.m3u8", "ard", "/filme/Film.mkv", "Film");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert
        var episodes = await _repository.GetRecentAsync(10);
        Assert.Equal(
            [("Film", null, null, 1), ("Beforeigners", "129848-012-A", GroupKeyOrigin.Arte, 1), ("Die Ente", "136819-000-A", GroupKeyOrigin.Arte, 3)],
            episodes.Select(episode => (episode.Title, episode.GroupKey, episode.GroupKeyOrigin, episode.Versions.Count)));
        Assert.Equal(["fra", "deu", "deu"], episodes[2].Versions.Select(version => version.Language));
        Assert.Equal([2, 1, 1], episodes[2].Versions.Select(version => version.Files.Count));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "replaced", []));

        // The next language belongs to them, too
        var spanish = new HistoryVersion { ItemId = "arte:136819-000-A:VE[ESP]", Files = [new HistoryFile { Path = "/filme/Ente.spa.mka", CreatedAt = DateTime.UtcNow }] };
        await _repository.AddAsync(new HistoryEpisode { SubscriptionId = _subscriptionId, GroupKey = "136819-000-A", GroupKeyOrigin = GroupKeyOrigin.Arte, Kind = VideoKind.Programme, Versions = [spanish] });
        Assert.Equal(4, (await _repository.GetRecentAsync(1)).Single().Versions.Count);
    }

    [Fact]
    public async Task Migration_ShouldLeaveACopyOfTheOldDatabase()
    {
        // Arrange
        AddRow("https://ard.de/film.mp4", "film", "/filme/Film.mkv", "Film");

        // Act: a second start changes nothing
        await _migrator.EnsureMigratedAsync();
        using var secondStart = new DatabaseMigrator(_database, Mock.Of<ILogger<DatabaseMigrator>>());
        await secondStart.EnsureMigratedAsync();

        // Assert: the plugin can go back to it
        var copy = Assert.Single(_database.Folder.GetFiles("*.bak")).FullName;
        Assert.Equal($"{_database.FilePath}.{LastOldMigration}.bak", copy);
        using var context = HistoryDatabase.Open(copy);
        Assert.Equal(LastOldMigration, context.Database.GetAppliedMigrations().Last());
        Assert.Equal(["film"], context.Database.SqlQuery<string>($"SELECT \"ItemId\" AS \"Value\" FROM \"DownloadHistory\""));
    }

    [Theory]
    [InlineData("")] // the user went back to it, downloaded more and updates again
    [InlineData(".tmp")] // the server was stopped in the middle of it
    public async Task Migration_ShouldReplaceAnOldCopy(string extension)
    {
        // Arrange
        var copy = $"{_database.FilePath}.{LastOldMigration}.bak";
        await File.WriteAllTextAsync(copy + extension, "old");
        AddRow("https://ard.de/film.mp4", "film", "/filme/Film.mkv", "Film");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert
        Assert.Equal(Path.GetFileName(copy), Assert.Single(_database.Folder.GetFiles("*.bak*")).Name);
        using var context = HistoryDatabase.Open(copy);
        Assert.Equal(["film"], context.Database.SqlQuery<string>($"SELECT \"ItemId\" AS \"Value\" FROM \"DownloadHistory\""));
    }

    [Fact]
    public async Task Migration_ShouldNotWaitForAServerThatWasStopped()
    {
        // Arrange
        using (var context = _database.CreateDbContext())
        {
            context.Database.ExecuteSqlRaw(CreateLock);
        }

        // Act: otherwise the whole server would not start any more
        await _migrator.EnsureMigratedAsync().WaitAsync(TimeSpan.FromSeconds(30));

        // Assert: neither does an earlier version of the plugin, if the user goes back to the copy
        Assert.Empty(await _repository.GetRecentAsync(10));
        using var copy = HistoryDatabase.Open(Assert.Single(_database.Folder.GetFiles("*.bak")).FullName);
        await copy.GetService<IMigrator>().MigrateAsync(LastOldMigration).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Migration_ShouldNotWaitForAServerThatWasStoppedDuringItsFirstStart()
    {
        // Arrange: only the lock is there
        using var database = new HistoryDatabase();
        using (var context = database.CreateDbContext())
        {
            context.Database.ExecuteSqlRaw(CreateLock);
        }

        using var migrator = new DatabaseMigrator(database, Mock.Of<ILogger<DatabaseMigrator>>());

        // Act
        await migrator.EnsureMigratedAsync().WaitAsync(TimeSpan.FromSeconds(30));

        // Assert
        using var migrated = database.CreateDbContext();
        Assert.Empty(migrated.Episodes);
    }

    [Fact]
    public async Task Migration_ShouldStillHappen_WhenThereIsNoCopy()
    {
        // Arrange: there is a folder with that name
        AddRow("https://ard.de/film.mp4", "film", "/filme/Film.mkv", "Film");
        Directory.CreateDirectory($"{_database.FilePath}.{LastOldMigration}.bak");

        // Act
        await _migrator.EnsureMigratedAsync();

        // Assert: the user has to know that there is no way back
        Assert.Single(await _repository.GetRecentAsync(10));
        _loggerMock.Verify(
            x => x.Log(LogLevel.Error, It.IsAny<EventId>(), It.Is<It.IsAnyType>((state, _) => $"{state}".Contains("There is NO copy of the database", StringComparison.Ordinal)), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task Migration_ShouldCreateANewDatabase()
    {
        // Arrange
        using var database = new HistoryDatabase();
        using var migrator = new DatabaseMigrator(database, Mock.Of<ILogger<DatabaseMigrator>>());

        // Act
        await migrator.EnsureMigratedAsync();

        // Assert
        using var context = database.CreateDbContext();
        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal("wal", await GetJournalModeAsync(context));
        Assert.Empty(context.Episodes);
        Assert.Empty(database.Folder.GetFiles("*.bak"));
    }

    [Fact]
    public async Task EveryStart_ShouldLetOthersReadWhileSomebodyWrites()
    {
        // Arrange: like after going back to a copy
        await _migrator.EnsureMigratedAsync();
        using var context = _database.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = 'delete'");
        using var nextStart = new DatabaseMigrator(_database, Mock.Of<ILogger<DatabaseMigrator>>());

        // Act
        await nextStart.EnsureMigratedAsync();

        // Assert
        Assert.Equal("wal", await GetJournalModeAsync(context));
    }

    private static async Task<string> GetJournalModeAsync(MediathekViewDlDbContext context)
    {
        await context.Database.OpenConnectionAsync();
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // Written like the earlier version did, a minute later each time.
    private void AddRow(string url, string itemId, string path, string title, Guid? subscriptionId = null, string language = "deu")
    {
        var time = _firstTime.AddMinutes(_rows++).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
        using var context = _database.CreateDbContext();
        context.Database.ExecuteSql(
            $"""
            INSERT INTO "DownloadHistory" ("SubscriptionId", "VideoUrl", "VideoUrlHash", "DownloadPath", "ItemId", "Title", "Language", "Timestamp")
            VALUES ({subscriptionId ?? _subscriptionId}, {url}, {HashOf(url)}, {path}, {itemId}, {title}, {language}, {time})
            """);
    }

    private static string HashOf(string url) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)));
}
