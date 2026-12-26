using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Database implementation of the download history repository.
/// </summary>
public sealed class DbDownloadHistoryRepository : IDownloadHistoryRepository, IDisposable
{
    private readonly IDbContextFactory<MediathekViewDlDbContext> _contextFactory;

    // Two versions of an episode that finish together would both find no episode and add one each.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="DbDownloadHistoryRepository"/> class.
    /// </summary>
    /// <param name="contextFactory">The factory for the database context.</param>
    public DbDownloadHistoryRepository(IDbContextFactory<MediathekViewDlDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <inheritdoc />
    public async Task AddAsync(HistoryEpisode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);

        foreach (var file in episode.Versions.SelectMany(version => version.Files))
        {
            file.UrlHash = file.Url is null ? null : HashUrl(file.Url);
        }

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            if (await FindIdAsync(context, episode).ConfigureAwait(false) is { } id)
            {
                Merge(await WithFiles(context.Episodes).SingleAsync(known => known.Id == id).ConfigureAwait(false), episode);
            }
            else
            {
                context.Episodes.Add(episode);
            }

            await context.SaveChangesAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> ContainsAsync(Guid subscriptionId, string? itemId, IEnumerable<string> videoUrls)
    {
        ArgumentNullException.ThrowIfNull(videoUrls);

        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

        // Two queries, because SQLite would not use an index for both conditions in one.
        if (!string.IsNullOrEmpty(itemId)
            && await context.Versions.AnyAsync(version => version.ItemId == itemId && version.Episode!.SubscriptionId == subscriptionId).ConfigureAwait(false))
        {
            return true;
        }

        var hashes = videoUrls.Where(url => !string.IsNullOrWhiteSpace(url)).Select(HashUrl).Distinct().ToList();
        return hashes.Count > 0
            && await context.Files.AnyAsync(file => hashes.Contains(file.UrlHash!) && file.Version!.Episode!.SubscriptionId == subscriptionId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HistoryFile>> GetVideosAsync(Guid subscriptionId, GroupKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // What was taken over from earlier versions of the plugin has no kind, and arte's key alone is enough, see FindIdAsync.
        var isKeyEnough = key.Origin == GroupKeyOrigin.Arte;
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await GetNormalVideos(context)
            .Where(file => file.Version!.Episode!.SubscriptionId == subscriptionId
                && file.Version.Episode.GroupKey == key.Value
                && file.Version.Episode.GroupKeyOrigin == key.Origin
                && (isKeyEnough || file.Version.Episode.Kind == null || (file.Version.Episode.Kind == key.Role.Kind && file.Version.Episode.PartNumber == key.Role.PartNumber)))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HistoryFile>> GetVideosAsync(Guid subscriptionId, IReadOnlyCollection<string> itemIds)
    {
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await GetNormalVideos(context)
            .Where(file => file.Version!.Episode!.SubscriptionId == subscriptionId && file.Version.ItemId != null && itemIds.Contains(file.Version.ItemId))
            .ToListAsync()
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string?> GetItemIdByPathAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Files
            .Where(file => file.Path == path && file.Version!.ItemId != null)
            .OrderByDescending(file => file.CreatedAt)
            .ThenByDescending(file => file.Id)
            .Select(file => file.Version!.ItemId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetItemIdsByDirectoryAsync(string directoryPath, int limit)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || limit <= 0)
        {
            return [];
        }

        var prefix = Path.TrimEndingDirectorySeparator(directoryPath) + Path.DirectorySeparatorChar;

        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Files
            .Where(file => file.Path!.StartsWith(prefix) && file.Version!.ItemId != null)
            .GroupBy(file => file.Version!.ItemId!)
            .OrderByDescending(files => files.Max(file => file.CreatedAt))
            .ThenByDescending(files => files.Max(file => file.Id))
            .Select(files => files.Key)
            .Take(limit)
            .ToListAsync()
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HistoryEpisode>> GetRecentAsync(int limit)
    {
        using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

        // Read one after another until there are enough episodes. Grouping them would go through the whole history each time.
        var ids = await context.Files
            .Where(file => file.Path != null)
            .OrderByDescending(file => file.CreatedAt)
            .ThenByDescending(file => file.Id)
            .Select(file => file.Version!.EpisodeId)
            .AsAsyncEnumerable()
            .Distinct()
            .Take(limit)
            .ToListAsync()
            .ConfigureAwait(false);
        var episodes = await WithFiles(context.Episodes)
            .AsNoTracking()
            .Where(episode => EF.Parameter(ids).Contains(episode.Id))
            .ToDictionaryAsync(episode => episode.Id)
            .ConfigureAwait(false);

        // One can be gone since the first query.
        return ids.Where(episodes.ContainsKey).Select(id => episodes[id]).ToList();
    }

    /// <inheritdoc />
    public async Task RemoveBySubscriptionIdAsync(Guid subscriptionId)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

            // The database deletes the versions and files along with them.
            await context.Episodes.Where(episode => episode.SubscriptionId == subscriptionId).ExecuteDeleteAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _writeLock.Dispose();

    // As a single query, SQLite would go through all versions and files even for one episode.
    private static IQueryable<HistoryEpisode> WithFiles(IQueryable<HistoryEpisode> episodes) =>
        episodes.Include(episode => episode.Versions).ThenInclude(version => version.Files).AsSplitQuery();

    /// <summary>
    /// Finds the episode in the history that a new one belongs to: by the key all versions share, by an entry they have in
    /// common, or because everything known about both is the same.
    /// </summary>
    private static async Task<int?> FindIdAsync(MediathekViewDlDbContext context, HistoryEpisode episode)
    {
        var episodes = context.Episodes.Where(known => known.SubscriptionId == episode.SubscriptionId);
        var sameVideo = episodes.Where(known => known.Kind == episode.Kind && known.PartNumber == episode.PartNumber);

        // The kind of what was taken over from earlier versions of the plugin is not known. And the pages of arte do not agree:
        // "Interview mit ..." is "Rencontre avec ..." in French. There, a trailer has a key of its own.
        var isKeyEnough = episode.GroupKeyOrigin == GroupKeyOrigin.Arte;
        if (episode.GroupKey is not null
            && await episodes
                .Where(known => known.GroupKey == episode.GroupKey && known.GroupKeyOrigin == episode.GroupKeyOrigin)
                .Where(known => isKeyEnough || known.Kind == null || (known.Kind == episode.Kind && known.PartNumber == episode.PartNumber))
                .Select(known => (int?)known.Id)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false) is { } byKey)
        {
            return byKey;
        }

        var itemIds = episode.Versions.Where(version => version.ItemId is not null).Select(version => version.ItemId!).ToList();
        if (await context.Versions
            .Where(version => itemIds.Contains(version.ItemId!) && version.Episode!.SubscriptionId == episode.SubscriptionId)
            .Select(version => (int?)version.EpisodeId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false) is { } byEntry)
        {
            return byEntry;
        }

        // Without a season, only the time tells two episodes with the same title apart ("Folge 5" of this year and of the last
        // one). All versions are listed with the same time.
        var hasNumber = episode.SeasonNumber is not null && episode.EpisodeNumber is not null;
        if (episode.Title is null || !(hasNumber || episode.BroadcastAt is not null))
        {
            return null;
        }

        return await sameVideo
            .Where(known => known.GroupKey == null || episode.GroupKey == null)
            .Where(known => known.SeriesName == episode.SeriesName
                && known.Title == episode.Title
                && known.SeasonNumber == episode.SeasonNumber
                && known.EpisodeNumber == episode.EpisodeNumber
                && known.AbsoluteEpisodeNumber == episode.AbsoluteEpisodeNumber
                && (hasNumber || known.BroadcastAt == episode.BroadcastAt))
            .Select(known => (int?)known.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
    }

    private static void Merge(HistoryEpisode known, HistoryEpisode episode)
    {
        if (episode.GroupKey is not null)
        {
            known.GroupKey = episode.GroupKey;
            known.GroupKeyOrigin = episode.GroupKeyOrigin;
        }

        // Of what was taken over from earlier versions of the plugin, hardly anything is known.
        if (known.Kind is null)
        {
            known.Kind = episode.Kind;
            known.PartNumber = episode.PartNumber;
        }

        known.SeriesName ??= episode.SeriesName;
        known.Title ??= episode.Title;
        known.SeasonNumber ??= episode.SeasonNumber;
        known.EpisodeNumber ??= episode.EpisodeNumber;
        known.AbsoluteEpisodeNumber ??= episode.AbsoluteEpisodeNumber;
        known.BroadcastAt ??= episode.BroadcastAt;

        foreach (var version in episode.Versions)
        {
            if (known.Versions.FirstOrDefault(other => version.ItemId is not null && other.ItemId == version.ItemId) is { } same)
            {
                Merge(same, version);
            }
            else
            {
                known.Versions.Add(version);
            }
        }
    }

    private static void Merge(HistoryVersion known, HistoryVersion version)
    {
        known.Language = version.Language ?? known.Language;
        known.HasAudiodescription = version.HasAudiodescription ?? known.HasAudiodescription;
        known.HasSignLanguage = version.HasSignLanguage ?? known.HasSignLanguage;
        known.HasClearLanguage = version.HasClearLanguage ?? known.HasClearLanguage;

        foreach (var file in version.Files)
        {
            // The same file once more, for example if the subscription ignores the history.
            if (known.Files.FirstOrDefault(other => other.Path == file.Path && (file.Path is not null || other.UrlHash == file.UrlHash)) is { } same)
            {
                known.Files.Remove(same);

                // MediathekView can list the entry with another ID later, and only with the old address.
                if (same.UrlHash is not null && same.UrlHash != file.UrlHash && known.Files.All(other => other.UrlHash != same.UrlHash))
                {
                    known.Files.Add(new HistoryFile { Origin = HistoryFileOrigin.Replaced, Url = same.Url, UrlHash = same.UrlHash, CreatedAt = same.CreatedAt });
                }
            }

            known.Files.Add(file);
        }
    }

    private static string HashUrl(string url)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToBase64String(bytes);
    }

    private static IQueryable<HistoryFile> GetNormalVideos(MediathekViewDlDbContext context) => context.Files
        .AsNoTracking()
        .Include(file => file.Version)
        .Where(file => file.Type == FileType.Video && file.Path != null)
        .Where(file => file.Version!.HasAudiodescription != true && file.Version.HasSignLanguage != true && file.Version.HasClearLanguage != true);
}
