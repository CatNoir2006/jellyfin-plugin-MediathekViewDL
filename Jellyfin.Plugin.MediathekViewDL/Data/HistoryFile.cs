using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// A file in the download history.
/// </summary>
[Index(nameof(Path))]
[Index(nameof(UrlHash))]
[Index(nameof(CreatedAt))]
public class HistoryFile
{
    /// <summary>
    /// Gets or sets the unique identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the version.
    /// </summary>
    public int VersionId { get; set; }

    /// <summary>
    /// Gets or sets the version.
    /// </summary>
    public HistoryVersion? Version { get; set; }

    /// <summary>
    /// Gets or sets how the file got into the history.
    /// </summary>
    public HistoryFileOrigin Origin { get; set; }

    /// <summary>
    /// Gets or sets the path, or null if there is no file, see <see cref="HistoryFileOrigin.Replaced"/>.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>
    /// Gets or sets what kind of file it is.
    /// </summary>
    public FileType? Type { get; set; }

    /// <summary>
    /// Gets or sets the address it was downloaded from.
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    /// Gets or sets the hash of the address. The addresses are long, this one is looked for.
    /// </summary>
    public string? UrlHash { get; set; }

    /// <summary>
    /// Gets or sets when it got into the history (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }
}
