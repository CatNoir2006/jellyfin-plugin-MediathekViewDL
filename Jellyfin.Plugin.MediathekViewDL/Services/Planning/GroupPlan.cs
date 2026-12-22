using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// What a subscription makes of an episode or film with all its versions.
/// </summary>
/// <param name="Key">The key of the group.</param>
/// <param name="Versions">The versions the subscription wants.</param>
/// <param name="Skipped">The versions it does not want, with the reason.</param>
public sealed record GroupPlan(GroupKey Key, IReadOnlyList<PlannedVersion> Versions, IReadOnlyList<SkippedVersion> Skipped);
