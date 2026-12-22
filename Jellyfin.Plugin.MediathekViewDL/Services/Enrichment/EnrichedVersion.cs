using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// One version of an episode or film with everything that is known about it.
/// </summary>
/// <param name="Entry">The MediathekView entry with its addresses and subtitles.</param>
/// <param name="Facts">The facts.</param>
public sealed record EnrichedVersion(ResultItemDto Entry, VersionFacts Facts);
