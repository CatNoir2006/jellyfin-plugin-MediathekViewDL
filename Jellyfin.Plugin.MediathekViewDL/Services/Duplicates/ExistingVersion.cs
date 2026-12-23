using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <summary>
/// A version that already exists.
/// </summary>
/// <param name="Version">The version.</param>
/// <param name="Reason">Where it exists.</param>
/// <param name="Text">The reason in words, for the log.</param>
/// <param name="FilePath">The file in the library, if that is the reason.</param>
public sealed record ExistingVersion(PlannedVersion Version, ExistenceReason Reason, string Text, string? FilePath = null)
{
    /// <summary>
    /// Gets a value indicating whether its soundtrack is already there, and not only planned with another entry of this run.
    /// </summary>
    public bool IsProcessed { get; init; } = true;
}
