using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// A version the subscription wants, and how it is saved.
/// </summary>
/// <param name="Entry">The MediathekView entry.</param>
/// <param name="Plan">The plan.</param>
public sealed record PlannedVersion(ResultItemDto Entry, DownloadPlan Plan);
