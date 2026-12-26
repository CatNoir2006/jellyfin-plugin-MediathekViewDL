using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// The download history: which versions of which episodes and films were downloaded, and as which files.
/// </summary>
public interface IDownloadHistoryRepository
{
    /// <summary>
    /// Adds an episode or film with its versions and files. If it is known, only what is new gets added.
    /// </summary>
    /// <param name="episode">The episode or film.</param>
    /// <returns>A task.</returns>
    Task AddAsync(HistoryEpisode episode);

    /// <summary>
    /// Tells whether a subscription already has a version.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="itemId">The identifier of the entry.</param>
    /// <param name="videoUrls">The addresses of its video. They still tell when MediathekView gave the entry another identifier.</param>
    /// <returns>True if the identifier or one of the addresses is known.</returns>
    Task<bool> ContainsAsync(Guid subscriptionId, string? itemId, IEnumerable<string> videoUrls);

    /// <summary>
    /// Gets the normal videos of an episode or film, as far as it is known without audio description and the like.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="key">The key of the episode or film.</param>
    /// <returns>The files with their versions. They can be gone by now.</returns>
    Task<IReadOnlyList<HistoryFile>> GetVideosAsync(Guid subscriptionId, GroupKey key);

    /// <summary>
    /// Gets the normal videos that were downloaded from some entries.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <param name="itemIds">The identifiers of the entries.</param>
    /// <returns>The files with their versions. They can be gone by now.</returns>
    Task<IReadOnlyList<HistoryFile>> GetVideosAsync(Guid subscriptionId, IReadOnlyCollection<string> itemIds);

    /// <summary>
    /// Gets the entry a file belongs to.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The identifier of the entry, or null if the file is not known.</returns>
    Task<string?> GetItemIdByPathAsync(string? path);

    /// <summary>
    /// Gets the entries the files in a folder and its subfolders belong to.
    /// </summary>
    /// <param name="directoryPath">The folder.</param>
    /// <param name="limit">The maximum number of entries.</param>
    /// <returns>The identifiers of the entries, newest first.</returns>
    Task<IReadOnlyList<string>> GetItemIdsByDirectoryAsync(string directoryPath, int limit);

    /// <summary>
    /// Gets the episodes and films with the newest files, together with their versions and files.
    /// </summary>
    /// <param name="limit">The maximum number of episodes and films.</param>
    /// <returns>The episodes and films, newest first. Those without a file are left out.</returns>
    Task<IReadOnlyList<HistoryEpisode>> GetRecentAsync(int limit);

    /// <summary>
    /// Forgets everything a subscription downloaded.
    /// </summary>
    /// <param name="subscriptionId">The subscription.</param>
    /// <returns>A task.</returns>
    Task RemoveBySubscriptionIdAsync(Guid subscriptionId);
}
