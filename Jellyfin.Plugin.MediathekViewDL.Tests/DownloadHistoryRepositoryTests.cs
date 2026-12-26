using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Runs against a real database in the memory.
/// </summary>
public sealed class DownloadHistoryRepositoryTests : IDisposable
{
    private static readonly DateTime _broadcast = new(2026, 12, 22, 19, 15, 0, DateTimeKind.Utc);

    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly HistoryDatabase _database = new();
    private readonly DbDownloadHistoryRepository _repository;

    // Every file a second later.
    private int _seconds;

    public DownloadHistoryRepositoryTests()
    {
        using var context = _database.CreateDbContext();
        context.Database.EnsureCreated();
        _repository = new DbDownloadHistoryRepository(_database);
    }

    public void Dispose()
    {
        _repository.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task GetRecentAsync_ShouldOnlyShowEpisodesWithAFile()
    {
        // Arrange: a replaced version is known, but there is nothing to show
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("film", CreateFile("/filme/Film.mkv"))));
        await _repository.AddAsync(CreateEpisode("Anderer Film", CreateVersion("replaced", CreateFile(null, "https://arte.tv/replaced.mp4"))));

        // Act
        var shown = await _repository.GetRecentAsync(1);

        // Assert
        Assert.Equal("Film", Assert.Single(shown).Title);
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "replaced", []));
        Assert.True(await _repository.ContainsAsync(_subscriptionId, "other", ["https://arte.tv/replaced.mp4"]));
    }

    [Fact]
    public async Task GetRecentAsync_ShouldBeginWithTheEpisodeThatHasTheNewestFile()
    {
        // Arrange: "A" gets another language last
        await _repository.AddAsync(CreateEpisode("A", CreateVersion("a", CreateFile("/a.mkv"))));
        await _repository.AddAsync(CreateEpisode("B", CreateVersion("b", CreateFile("/b.mkv"))));
        await _repository.AddAsync(CreateEpisode("C", CreateVersion("c", CreateFile("/c.mkv"))));
        await _repository.AddAsync(CreateEpisode("A", CreateVersion("a2", CreateFile("/a.fra.mka"))));

        // Act
        var shown = await _repository.GetRecentAsync(2);

        // Assert: all files of an episode, not only the newest ones
        Assert.Equal(["A", "C"], shown.Select(episode => episode.Title));
        Assert.Equal(["/a.mkv", "/a.fra.mka"], shown[0].Versions.SelectMany(version => version.Files).Select(file => file.Path));
        Assert.All(shown[0].Versions.SelectMany(version => version.Files), file => Assert.Equal(DateTimeKind.Utc, file.CreatedAt.Kind));
    }

    [Fact]
    public async Task GetRecentAsync_ShouldNotMindALargeLimit()
    {
        // Arrange: SQLite takes at most 32,766 parameters
        using var context = _database.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync(
            """
            WITH RECURSIVE "Numbers" ("Id") AS (SELECT 1 UNION ALL SELECT "Id" + 1 FROM "Numbers" WHERE "Id" < 33000)
            INSERT INTO "Episodes" ("Id") SELECT "Id" FROM "Numbers";
            INSERT INTO "Versions" ("Id", "EpisodeId") SELECT "Id", "Id" FROM "Episodes";
            INSERT INTO "Files" ("Id", "VersionId", "Origin", "Path", "CreatedAt") SELECT "Id", "Id", 'Library', "Id", '2026-12-24' FROM "Versions";
            """);

        // Act & Assert
        Assert.Equal(33000, (await _repository.GetRecentAsync(100000)).Count);
    }

    [Theory]
    [InlineData("film", "https://ard.de/other.mp4", true)]
    [InlineData("other", "https://ard.de/film.mp4", true)] // the same video under a new ID
    [InlineData("other", "https://ard.de/other.mp4", false)]
    [InlineData("", "https://ard.de/other.mp4", false)]
    [InlineData(null, "", false)]
    public async Task ContainsAsync_ShouldKnowTheEntryAndItsAddress(string? itemId, string url, bool expected)
    {
        // Arrange: one entry without an ID and one without an address
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("film", CreateFile("/filme/Film.mkv", "https://ard.de/film.mp4"))));
        await _repository.AddAsync(CreateEpisode("Ohne", CreateVersion(null, CreateFile("/filme/Ohne.mkv", null))));

        // Act
        var isKnown = await _repository.ContainsAsync(_subscriptionId, itemId, ["https://ard.de/film_hd.mp4", url]);

        // Assert
        Assert.Equal(expected, isKnown);
        Assert.False(await _repository.ContainsAsync(Guid.NewGuid(), itemId, [url]));
    }

    [Fact]
    public async Task GetItemIdByPathAsync_ShouldTakeTheLatestEntry()
    {
        // Arrange: the file was downloaded again from another entry, and the first one once more after that
        const string Path = "/serien/Tatort/Film.mkv";
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("first", CreateFile(Path))));
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("second", CreateFile(Path))));
        var second = await _repository.GetItemIdByPathAsync(Path);
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("first", CreateFile(Path))));

        // Act
        var third = await _repository.GetItemIdByPathAsync(Path);

        // Assert
        Assert.Equal(("second", "first"), (second, third));
        Assert.Null(await _repository.GetItemIdByPathAsync("/serien/Tatort/Film"));
        Assert.Null(await _repository.GetItemIdByPathAsync(null));
    }

    [Fact]
    public async Task GetItemIdsByDirectoryAsync_ShouldNameEveryEntryOnce()
    {
        // Arrange
        await _repository.AddAsync(CreateEpisode("A", CreateVersion("a", CreateFile("/serien/Tatort/S01/A.mkv"), CreateFile("/serien/Tatort/S01/A.vtt"))));
        await _repository.AddAsync(CreateEpisode("B", CreateVersion("b", CreateFile("/serien/Tatort/B.mkv"))));
        await _repository.AddAsync(CreateEpisode("C", CreateVersion("c", CreateFile("/serien/Tatort 2/C.mkv"))));
        await _repository.AddAsync(CreateEpisode("D", CreateVersion(null, CreateFile("/serien/Tatort/D.mkv"))));

        // Act & Assert
        Assert.Equal(["b", "a"], await _repository.GetItemIdsByDirectoryAsync("/serien/Tatort", 5));
        Assert.Equal(["b"], await _repository.GetItemIdsByDirectoryAsync("/serien/Tatort/", 1));
        Assert.Empty(await _repository.GetItemIdsByDirectoryAsync(string.Empty, 5));
    }

    [Theory]
    [InlineData("S01E05", "S01E05", true)]
    [InlineData("S01E05", "S01E06", false)] // both episodes are called "Folge" or have no title of their own
    [InlineData("S01E05 time0", "S01E05 time14", true)] // a repeat
    [InlineData("E05 time0", "E05 time0", true)]
    [InlineData("E05 time0", "E05 time14", false)] // without a season, the numbers begin again each year
    [InlineData("S01E05 trailer", "S01E05", false)]
    [InlineData("S01E05 part1", "S01E05 part2", false)]
    [InlineData("time0", "time0", true)] // no number: the audio description is broadcast together with the normal version
    [InlineData("time0", "time14", false)] // "Rendezvous Kultur" of another week
    [InlineData("", "", false)] // nothing known but the title
    [InlineData("arte1", "arte1", true)]
    [InlineData("arte1 S01E05", "arte2 S01E05", false)] // arte knows better
    [InlineData("arte1 S01E05", "S01E05", true)]
    [InlineData("arte1 title", "arte1", true)] // every language has its own title
    [InlineData("arte1 interview", "arte1", true)] // only the German page calls it one: "Rencontre avec ..."
    [InlineData("arte1 part1", "arte1", true)]
    [InlineData("id1", "id1", true)]
    [InlineData("id1 trailer", "id1", false)] // MediathekView gives a trailer the key of its episode
    [InlineData("id1 part1", "id1 part2", false)]
    [InlineData("id1", "arte1", false)] // another kind of key, although it is the same text
    [InlineData("S01E05 byhand", "S01E05", false)]
    [InlineData("S01E05 series", "S01E05", false)]
    public async Task AddAsync_ShouldPutTheVersionsOfAnEpisodeTogether(string first, string second, bool isSame)
    {
        // Act
        await _repository.AddAsync(CreateEpisode(first, "first"));
        await _repository.AddAsync(CreateEpisode(second, "second"));

        // Assert
        using var context = _database.CreateDbContext();
        Assert.Equal(isSame ? 1 : 2, context.Episodes.Count());
        Assert.Equal(2, context.Versions.Count());
        Assert.Equal(2, context.Files.Count());
    }

    [Fact]
    public async Task AddAsync_ShouldRecognizeTheEpisodeByItsEntries_WhenItGetsAKeyLater()
    {
        // Arrange: from an earlier version of the plugin, nothing but the entry is known
        await _repository.AddAsync(new HistoryEpisode { SubscriptionId = _subscriptionId, Title = "Alter Titel", Versions = [CreateVersion("film", CreateFile("/filme/Film.mkv"))] });

        // Act: the known entry together with a new one, then another one with the same key
        var known = CreateEpisode("arte1 S01E05", "film");
        known.Versions.Add(CreateVersion("fra", CreateFile("/filme/Film.fra.mka")));
        await _repository.AddAsync(known);
        await _repository.AddAsync(CreateEpisode("arte1", "spa"));

        // Assert
        var episode = Assert.Single(await _repository.GetRecentAsync(10));
        Assert.Equal(("Alter Titel", "arte1", GroupKeyOrigin.Arte, VideoKind.Programme, 1, 5), (episode.Title, episode.GroupKey, episode.GroupKeyOrigin, episode.Kind, episode.SeasonNumber, episode.EpisodeNumber));
        Assert.Equal(_broadcast, episode.BroadcastAt);
        Assert.Equal(["film", "fra", "spa"], episode.Versions.Select(version => version.ItemId));
    }

    [Fact]
    public async Task AddAsync_ShouldReplaceAFile_ThatWasDownloadedAgain()
    {
        // Arrange
        var version = CreateVersion("film", CreateFile("/filme/Film.mkv", "https://ard.de/film.mp4"), CreateFile(null, "https://ard.de/a.mp4"), CreateFile(null, "https://ard.de/b.mp4"));
        await _repository.AddAsync(CreateEpisode("Film", version));
        var again = CreateFile("/filme/Film.mkv", "https://ard.de/film_hd.mp4");

        // Act: this time it is clear that the version is no German one
        var changed = CreateVersion("film", again, CreateFile(null, "https://ard.de/b.mp4"));
        changed.Language = "fra";
        changed.HasAudiodescription = true;
        await _repository.AddAsync(CreateEpisode("Film", changed));

        // Assert
        var known = Assert.Single(Assert.Single(await _repository.GetRecentAsync(10)).Versions);
        Assert.Equal(("fra", true), (known.Language, known.HasAudiodescription));
        var file = Assert.Single(known.Files, file => file.Path is not null);
        Assert.Equal(("https://ard.de/film_hd.mp4", again.CreatedAt), (file.Url, file.CreatedAt));

        // Every address still tells that it is the same video, but none is there twice
        string[] addresses = ["https://ard.de/a.mp4", "https://ard.de/b.mp4", "https://ard.de/film.mp4", "https://ard.de/film_hd.mp4"];
        Assert.Equal(addresses, known.Files.Select(file => file.Url).Order(StringComparer.Ordinal));
        Assert.All(addresses, address => Assert.True(_repository.ContainsAsync(_subscriptionId, null, [address]).Result));
    }

    [Fact]
    public async Task AddAsync_ShouldNotGrow_WhenTheAddressChangesBackAndForth()
    {
        // Act
        foreach (var quality in new[] { "sd", "hd", "sd", "hd", "sd" })
        {
            await _repository.AddAsync(CreateEpisode("Film", CreateVersion("film", CreateFile("/filme/Film.mkv", $"https://ard.de/{quality}.mp4"))));
        }

        // Assert
        var files = Assert.Single(Assert.Single(await _repository.GetRecentAsync(10)).Versions).Files;
        Assert.Equal("https://ard.de/sd.mp4", Assert.Single(files, file => file.Path is not null).Url);
        Assert.Equal(["https://ard.de/hd.mp4", "https://ard.de/sd.mp4"], files.Where(file => file.Path is null).Select(file => file.Url).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AddAsync_ShouldOnlyAddOneEpisode_WhenItsVersionsFinishTogether()
    {
        // Act
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => _repository.AddAsync(CreateEpisode("arte1", $"version {i}")))));

        // Assert
        Assert.Equal(20, Assert.Single(await _repository.GetRecentAsync(100)).Versions.Count);
    }

    [Fact]
    public async Task GetVideosAsync_ShouldOnlyFindTheNormalVideosOfTheEpisode()
    {
        // Arrange: a soundtrack, an audio description, sign language, a trailer, a part, another programme, another origin, by hand
        var key = new GroupKey("arte1", GroupKeyOrigin.MediathekView, new VideoRole(VideoKind.Programme, null));
        async Task AddAsync(string name, string words, Action<HistoryEpisode>? change = null)
        {
            var episode = CreateEpisode(words, name);
            episode.Versions.Single().Files.Single().Type = FileType.Video;
            change?.Invoke(episode);
            await _repository.AddAsync(episode);
        }

        await AddAsync("second", "id1");
        await AddAsync("first", "id1");
        await AddAsync("audio", "id1", episode => episode.Versions.Single().Files.Single().Type = FileType.Audio);
        await AddAsync("ad", "id1", episode => episode.Versions.Single().HasAudiodescription = true);
        await AddAsync("ks", "id1", episode => episode.Versions.Single().HasClearLanguage = true);
        await AddAsync("dgs", "id1", episode => episode.Versions.Single().HasSignLanguage = true);
        await AddAsync("trailer", "id1 trailer");
        await AddAsync("part", "id1 part1");
        await AddAsync("other", "id2");
        await AddAsync("origin", "arte1");
        await AddAsync("byhand", "id1 byhand");

        // Act
        var videos = await _repository.GetVideosAsync(_subscriptionId, key);

        // Assert
        Assert.Equal(["/serien/first.mkv deu", "/serien/second.mkv deu"], videos.Select(video => $"{video.Path} {video.Version?.Language}").Order(StringComparer.Ordinal));
        Assert.Equal("/serien/part.mkv", Assert.Single(await _repository.GetVideosAsync(_subscriptionId, key with { Role = new VideoRole(VideoKind.Programme, 1) })).Path);
    }

    [Fact]
    public async Task GetVideosAsync_ShouldFindTheVideo_OfAnEntry()
    {
        // Arrange
        foreach (var name in new[] { "film", "other", "signed" })
        {
            var episode = CreateEpisode(name, name);
            episode.Versions.Single().ItemId = name;
            episode.Versions.Single().HasSignLanguage = name == "signed";
            episode.Versions.Single().Files.Single().Type = FileType.Video;
            await _repository.AddAsync(episode);
        }

        // Act
        var videos = await _repository.GetVideosAsync(_subscriptionId, ["film", "signed", "missing"]);
        var ofOthers = await _repository.GetVideosAsync(Guid.NewGuid(), ["film"]);

        // Assert
        Assert.Equal(("/serien/film.mkv", 0), (Assert.Single(videos).Path, ofOthers.Count));
    }

    [Fact]
    public async Task GetVideosAsync_ShouldFindAnInterviewOfArte_ThatOnlyTheGermanPageCallsOne()
    {
        // Arrange: "Rencontre avec ..." on the French page
        var episode = CreateEpisode("arte1", "rencontre");
        episode.Versions.Single().Files.Single().Type = FileType.Video;
        await _repository.AddAsync(episode);

        // Act
        var videos = await _repository.GetVideosAsync(_subscriptionId, new GroupKey("arte1", GroupKeyOrigin.Arte, new VideoRole(VideoKind.Interview, null)));

        // Assert
        Assert.Equal("/serien/rencontre.mkv", Assert.Single(videos).Path);
    }

    [Fact]
    public async Task RemoveBySubscriptionIdAsync_ShouldLeaveNothingBehind()
    {
        // Arrange
        var other = CreateEpisode("Film", CreateVersion("film", CreateFile("/filme/Film.mkv", "https://ard.de/film.mp4")));
        other.SubscriptionId = null;
        await _repository.AddAsync(CreateEpisode("Film", CreateVersion("film", CreateFile("/serien/Film.mkv", "https://ard.de/film.mp4"))));
        await _repository.AddAsync(other);

        // Act
        await _repository.RemoveBySubscriptionIdAsync(_subscriptionId);

        // Assert: what was downloaded by hand stays
        Assert.False(await _repository.ContainsAsync(_subscriptionId, "film", ["https://ard.de/film.mp4"]));
        using var context = _database.CreateDbContext();
        Assert.Equal("/filme/Film.mkv", Assert.Single(context.Files).Path);
        Assert.Single(context.Versions);
        Assert.Null(Assert.Single(context.Episodes).SubscriptionId);
    }

    /// <summary>
    /// Creates an episode from words: "S01E05", "E05", "part1", "time14" (days before), "arte1" and "id1" (key of arte or MediathekView), "trailer", "interview", "title", "series", "byhand".
    /// </summary>
    private HistoryEpisode CreateEpisode(string words, string itemId)
    {
        var parts = words.Split(' ');
        var key = Array.Find(parts, part => part.StartsWith("arte", StringComparison.Ordinal) || part.StartsWith("id", StringComparison.Ordinal));
        var time = Array.Find(parts, part => part.StartsWith("time", StringComparison.Ordinal));
        var number = Array.Find(parts, part => part.StartsWith('S') || part.StartsWith('E'));
        return new HistoryEpisode
        {
            SubscriptionId = parts.Contains("byhand") ? null : _subscriptionId,
            GroupKey = key?.Replace("id", "arte", StringComparison.Ordinal),
            GroupKeyOrigin = key is null ? null : key[0] == 'a' ? GroupKeyOrigin.Arte : GroupKeyOrigin.MediathekView,
            Kind = parts.Contains("trailer") ? VideoKind.Trailer : parts.Contains("interview") ? VideoKind.Interview : VideoKind.Programme,
            PartNumber = Array.Find(parts, part => part.StartsWith("part", StringComparison.Ordinal))?[^1] - '0',
            SeriesName = parts.Contains("series") ? "Andere Serie" : "Serie",
            Title = parts.Contains("title") ? "Titre" : "Titel",
            SeasonNumber = number?[0] == 'S' ? 1 : null,
            EpisodeNumber = number?[^1] - '0',
            BroadcastAt = time is not null ? _broadcast.AddDays(-int.Parse(time[4..])) : number is not null ? _broadcast : null,
            Versions = [CreateVersion(itemId, CreateFile($"/serien/{itemId}.mkv"))],
        };
    }

    private HistoryEpisode CreateEpisode(string title, HistoryVersion version) => new()
    {
        SubscriptionId = _subscriptionId,
        Kind = VideoKind.Programme,
        Title = title,
        BroadcastAt = _broadcast,
        Versions = [version],
    };

    private static HistoryVersion CreateVersion(string? itemId, params HistoryFile[] files) => new() { ItemId = itemId, Language = "deu", Files = files.ToList() };

    private HistoryFile CreateFile(string? path, string? url = null) => new()
    {
        Origin = path is null ? HistoryFileOrigin.Replaced : HistoryFileOrigin.Downloaded,
        Path = path,
        Url = url,
        CreatedAt = _broadcast.AddSeconds(Interlocked.Increment(ref _seconds)),
    };
}
