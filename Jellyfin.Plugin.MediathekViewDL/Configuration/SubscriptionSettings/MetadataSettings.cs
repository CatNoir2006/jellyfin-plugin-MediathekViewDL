namespace Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

/// <summary>
/// Settings for metadata and file naming.
/// </summary>
public record MetadataSettings
{
    /// <summary>
    /// Gets a value indicating whether to create a local .nfo file with metadata (Episode number, description, etc.).
    /// </summary>
    public bool CreateNfo { get; init; } = false;

    /// <summary>
    /// Gets the language code (3-letter ISO) to use when the language cannot be detected or is detected as "und" (e.g. for OV content).
    /// </summary>
    public string? OriginalLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether to append the broadcast date to the title.
    /// Useful for shows that don't have unique titles or season/episode numbers.
    /// </summary>
    public bool AppendDateToTitle { get; init; }

    /// <summary>
    /// Gets a value indicating whether to append the broadcast time to the title.
    /// Useful for shows that air multiple times a day (e.g. news).
    /// </summary>
    public bool AppendTimeToTitle { get; init; }

    /// <summary>
    /// Gets a value indicating whether to keep the original title without any automatic cleanup (e.g. removing features, date/time or language info).
    /// </summary>
    public bool KeepOriginalTitle { get; init; }

    /// <summary>
    /// Gets fixed text to remove from the episode title in the NFO - the title Jellyfin shows - one
    /// entry per line, e.g. "Die Trödel-Show mit Horst Lichter". Removed case-insensitively together
    /// with the separator joining it to the rest of the title. The file name is not affected: it
    /// keeps the title as the broadcaster sent it. Ignored when <see cref="KeepOriginalTitle"/> is set.
    /// </summary>
    public string? TitleRemovals { get; init; }

    /// <summary>
    /// Gets a value indicating whether episode numbers in file names get at least three digits
    /// ("S2026E005" instead of "S2026E05"), for shows with more than 99 episodes per season.
    /// </summary>
    public bool ThreeDigitEpisodeNumbers { get; init; }

    /// <summary>
    /// Gets fixed text appended to the title in file names only, never in the NFO title - e.g.
    /// " - Die Trödel-Show mit Horst Lichter", so that every file name ends the same way. Not
    /// appended when the title already ends with it. Empty = nothing appended.
    /// </summary>
    public string? FileNameSuffix { get; init; }
}
