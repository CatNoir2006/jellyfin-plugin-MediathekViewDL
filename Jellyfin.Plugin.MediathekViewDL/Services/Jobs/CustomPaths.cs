namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// The folder and names chosen by the user instead of the usual ones.
/// </summary>
/// <param name="Directory">The folder.</param>
/// <param name="FileName">The name of the video file.</param>
/// <param name="SubtitleName">The name of the subtitle file, or null for the usual one.</param>
public sealed record CustomPaths(string Directory, string FileName, string? SubtitleName);
