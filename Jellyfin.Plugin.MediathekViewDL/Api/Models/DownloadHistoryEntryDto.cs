using System;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Models;

/// <summary>
/// Represents a file in the download history.
/// </summary>
public class DownloadHistoryEntryDto
{
    /// <summary>
    /// Gets the unique identifier.
    /// </summary>
    public int Id { get; init; }

    /// <summary>
    /// Gets the subscription identifier. Empty if it was downloaded by hand.
    /// </summary>
    public Guid SubscriptionId { get; init; }

    /// <summary>
    /// Gets the address the file was downloaded from. Empty if it was found in the library.
    /// </summary>
    public string VideoUrl { get; init; } = string.Empty;

    /// <summary>
    /// Gets the path of the file.
    /// </summary>
    public string DownloadPath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the item identifier from the provider.
    /// </summary>
    public string ItemId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the title of the downloaded item.
    /// </summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// Gets the language code of the downloaded item.
    /// </summary>
    public string Language { get; init; } = string.Empty;

    /// <summary>
    /// Gets the timestamp when the download was recorded.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; }
}
