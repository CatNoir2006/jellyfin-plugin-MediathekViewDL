namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// What the plugin noted in a file.
/// </summary>
/// <param name="Metadata">The metadata, or null if there is none.</param>
/// <param name="IsUnreadable">
/// Whether the file could not be read this time, e.g. because a network drive did not answer. Then nothing is known about it.
/// </param>
public readonly record struct EmbeddedMetadata(MediaMetadata? Metadata, bool IsUnreadable = false);
