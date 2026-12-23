using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <summary>
/// Which versions of an episode or film are missing and which already exist. If there are some of both, the
/// episode is known and only gets another version.
/// </summary>
/// <param name="Key">The key of the group.</param>
/// <param name="Missing">The versions still to download.</param>
/// <param name="Existing">The versions that already exist, with the reason.</param>
public sealed record DuplicateCheck(GroupKey Key, IReadOnlyList<PlannedVersion> Missing, IReadOnlyList<ExistingVersion> Existing);
