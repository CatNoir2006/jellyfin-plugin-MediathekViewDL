using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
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
    /// Gets the key of the group the version belongs to, or null for a download by hand.
    /// </summary>
    public GroupKey? Group { get; init; }

    /// <summary>
    /// Gets other entries with the same soundtrack, best first. They step in if this one has no video that fits the settings.
    /// </summary>
    public IReadOnlyList<PlannedVersion> Alternatives { get; init; } = [];

    /// <summary>
    /// Gets the entries of MediathekView with the same soundtrack that arte's versions were put in place of. They count as
    /// downloaded together with this one, and must not come again once arte is not asked any more.
    /// </summary>
    public IReadOnlyList<ResultItemDto> Replaced { get; init; } = [];

    /// <summary>
    /// Changes the plan, also that of the entries that can step in.
    /// </summary>
    /// <param name="change">The change.</param>
    /// <returns>The version.</returns>
    public PlannedVersion WithPlan(Func<DownloadPlan, DownloadPlan> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return this with { Plan = change(Plan), Alternatives = Alternatives.Select(version => version.WithPlan(change)).ToList() };
    }
}
