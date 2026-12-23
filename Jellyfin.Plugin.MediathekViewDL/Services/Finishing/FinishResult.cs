namespace Jellyfin.Plugin.MediathekViewDL.Services.Finishing;

/// <summary>
/// What is left to say about a job after it was finished.
/// </summary>
/// <param name="IsComplete">Whether everything is there. Otherwise the job is not in the history, and the next subscription
/// run tries the rest again. Not with the enhanced duplicate detection: it is content with the video in the library.</param>
/// <param name="Error">What went wrong while finishing, in words for the user, or null.</param>
public sealed record FinishResult(bool IsComplete, string? Error = null);
