using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// A new job, or the reason why there is none.
/// </summary>
/// <param name="Job">The job, or null.</param>
/// <param name="Failure">The reason, or null if there is a job.</param>
/// <param name="Text">The reason in words, for the log.</param>
public sealed record JobResult(DownloadJob? Job, JobFailure? Failure = null, string? Text = null);
