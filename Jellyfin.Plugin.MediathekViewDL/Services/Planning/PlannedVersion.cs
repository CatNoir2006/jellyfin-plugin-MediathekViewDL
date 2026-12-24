using System.Collections.Generic;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// A version the subscription wants, and how it is saved.
/// </summary>
/// <param name="Entry">The MediathekView entry.</param>
/// <param name="Plan">The plan.</param>
public sealed record PlannedVersion(ResultItemDto Entry, DownloadPlan Plan)
{
    /// <summary>
    /// Gets other entries with the same soundtrack, best first. They step in if this one has no video that fits the settings.
    /// </summary>
    public IReadOnlyList<PlannedVersion> Alternatives { get; init; } = [];
}
