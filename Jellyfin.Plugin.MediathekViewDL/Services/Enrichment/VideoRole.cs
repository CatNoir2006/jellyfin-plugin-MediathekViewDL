namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Which video of an episode or film an entry shows. Only entries with the same role are versions of each
/// other: a trailer is not the episode in another version, nor is its second half.
/// </summary>
/// <param name="Kind">What the video is to the episode.</param>
/// <param name="PartNumber">The part, if the broadcaster shows the episode as several videos.</param>
public sealed record VideoRole(VideoKind Kind, int? PartNumber);
