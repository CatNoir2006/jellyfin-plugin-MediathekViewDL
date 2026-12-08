using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Interface for the download history repository.
/// </summary>
public interface IDownloadHistoryRepository
{
    /// <summary>
    /// Adds a new entry to the download history.
    /// </summary>
    /// <param name="videoUrl">The Video Url.</param>
    /// <param name="itemId">The MediathekView Id.</param>
    /// <param name="subscriptionId">The SubId.</param>
    /// <param name="downloadPath">The Download Path.</param>
    /// <param name="title">The Title of the Item.</param>
    /// <param name="language">The language.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task AddAsync(string videoUrl, string itemId, Guid subscriptionId, string downloadPath, string title, string? language);

    /// <summary>
    /// Checks if a video URL has already been downloaded.
    /// </summary>
    /// <param name="videoUrl">The video URL.</param>
    /// <returns>True if the video exists in history, otherwise false.</returns>
    Task<bool> ExistsByUrlAsync(string videoUrl);

    /// <summary>
    /// Checks if an item with the given item ID exists in the download history.
    /// </summary>
    /// <param name="itemId">The id of the item in MediathekView.</param>
    /// <returns>True if the video exists in history, otherwise false.</returns>
    Task<bool> ExistsByItemIdAsync(string itemId);

    /// <summary>
    /// Gets whether a download history entry exists for the specified video URL and subscription ID.
    /// </summary>
    /// <param name="videoUrl">The url of the video.</param>
    /// <param name="subscriptionId">The Id of the Sub.</param>
    /// <returns>True if the video exists in history, otherwise false.</returns>
    Task<bool> ExistsByUrlAndSubscriptionIdAsync(string videoUrl, Guid subscriptionId);

    /// <summary>
    /// Gets whether a download history entry exists for the specified item ID and subscription ID.
    /// </summary>
    /// <param name="itemId">The Item Id.</param>
    /// <param name="subscriptionId">The SubID.</param>
    /// <returns>True if the video exists in history, otherwise false.</returns>
    Task<bool> ExistsByItemIdAndSubscriptionIdAsync(string itemId, Guid subscriptionId);

    /// <summary>
    /// Gets whether a download history entry exists for any of the specified video URLs and subscription ID.
    /// This is used as a more robust duplicate detection than the item ID alone, because the API item ID
    /// can change when an entry is re-published or de-duplicated while the video URL stays the same.
    /// </summary>
    /// <param name="videoUrls">The candidate video URLs.</param>
    /// <param name="subscriptionId">The SubID.</param>
    /// <returns>True if any of the video URLs exists in history, otherwise false.</returns>
    Task<bool> ExistsByAnyUrlAndSubscriptionIdAsync(IEnumerable<string> videoUrls, Guid subscriptionId);

    /// <summary>
    /// Checks if a video URL hash has already been downloaded.
    /// </summary>
    /// <param name="videoUrlHash">The hash of the video URL.</param>
    /// <returns>True if the video exists in history, otherwise false.</returns>
    Task<bool> ExistsByHashAsync(string videoUrlHash);

    /// <summary>
    /// Gets a download history entry by the video URL.
    /// </summary>
    /// <param name="videoUrl">The video URL.</param>
    /// <returns>The history entry, or null if not found.</returns>
    Task<DownloadHistoryEntry?> GetByVideoUrlAsync(string videoUrl);

    /// <summary>
    /// Gets a download history entry by the item ID and subscription ID.
    /// </summary>
    /// <param name="itemId">The mediathekView item id.</param>
    /// <param name="subscriptionId">The sub Id.</param>
    /// <returns>The history entry, or null if not found.</returns>
    Task<DownloadHistoryEntry?> GetByItemIdAndSubscriptionIdAsync(string itemId, Guid subscriptionId);

    /// <summary>
    /// Gets a download history entry by the item ID.
    /// </summary>
    /// <param name="itemId">The mediathekView item id.</param>
    /// <returns>The history entry, or null if not found.</returns>
    Task<DownloadHistoryEntry?> GetByItemIdAsync(string itemId);

    /// <summary>
    /// Gets a download history entry by the video URL and subscription ID.
    /// </summary>
    /// <param name="videoUrl">The video Url.</param>
    /// <param name="subscriptionId">The sub Id.</param>
    /// <returns>The history entry, or null if not found.</returns>
    Task<DownloadHistoryEntry?> GetByUrlAndSubscriptionIdAsync(string videoUrl, Guid subscriptionId);

    /// <summary>
    /// Gets all download history entries for a specific subscription.
    /// </summary>
    /// <param name="subscriptionId">The subscription identifier.</param>
    /// <returns>A collection of download history entries.</returns>
    Task<IEnumerable<DownloadHistoryEntry>> GetBySubscriptionIdAsync(Guid subscriptionId);

    /// <summary>
    /// Removes all download history entries for a specific subscription.
    /// </summary>
    /// <param name="subscriptionId">The SubId.</param>
    /// <returns>The Task.</returns>
    Task RemoveBySubscriptionIdAsync(Guid subscriptionId);

    /// <summary>
    /// Gets the most recent download history entries.
    /// </summary>
    /// <param name="limit">The maximum number of entries to return.</param>
    /// <returns>A collection of download history entries.</returns>
    Task<IEnumerable<DownloadHistoryEntry>> GetRecentHistoryAsync(int limit);

    /// <summary>
    /// Gets the most recent download history entry whose download path matches the given file path.
    /// Only entries with a MediathekView item ID are considered.
    /// </summary>
    /// <param name="downloadPath">The full path of the downloaded file.</param>
    /// <returns>The history entry, or null if not found.</returns>
    Task<DownloadHistoryEntry?> GetByDownloadPathAsync(string downloadPath);

    /// <summary>
    /// Gets the most recent download history entries whose download path is located inside the given directory
    /// (including sub directories). Only entries with a MediathekView item ID are considered.
    /// </summary>
    /// <param name="directoryPath">The directory path.</param>
    /// <param name="limit">The maximum number of entries to return.</param>
    /// <returns>The history entries, newest first.</returns>
    Task<IReadOnlyList<DownloadHistoryEntry>> GetByDirectoryAsync(string directoryPath, int limit);
}
