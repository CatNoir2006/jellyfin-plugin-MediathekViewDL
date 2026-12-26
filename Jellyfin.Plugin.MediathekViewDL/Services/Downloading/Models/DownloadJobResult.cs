using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

/// <summary>
/// Represents the result of a download job execution with per-item details.
/// </summary>
public sealed class DownloadJobResult
{
    /// <summary>
    /// Gets a value indicating whether the overall job was successful, also if the broadcaster does not have one of the subtitles.
    /// </summary>
    public bool Success { get; init; }

    /// <summary>
    /// Gets a value indicating whether the job was cancelled. The item results tell what was saved until then.
    /// </summary>
    public bool IsCancelled { get; init; }

    /// <summary>
    /// Gets what stopped the whole job, or null if at most single files failed.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Gets the per-item results.
    /// </summary>
    public IReadOnlyList<DownloadItemResult> ItemResults { get; init; } = [];
}
