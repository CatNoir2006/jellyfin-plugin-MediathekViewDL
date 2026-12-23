namespace Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

/// <summary>
/// Settings for series parsing and handling.
/// </summary>
public record SeriesSettings
{
    /// <summary>
    /// Gets a value indicating whether to only download episodes: videos with season and episode, with a number
    /// counted through all seasons ("Folge 5") or with a date.
    /// </summary>
    public bool EnforceSeriesParsing { get; init; }

    /// <summary>
    /// Gets a value indicating whether to treat videos that are not recognized as episodes as extras.
    /// This Option is ignored if EnforceSeriesParsing is true.
    /// </summary>
    public bool TreatNonEpisodesAsExtras { get; init; }

    /// <summary>
    /// Gets a value indicating whether trailers should be saved (only if TreatNonEpisodesAsExtras is true).
    /// </summary>
    public bool SaveTrailers { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether interviews should be saved (only if TreatNonEpisodesAsExtras is true).
    /// </summary>
    public bool SaveInterviews { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether generic extras (not trailers/interviews) should be saved (only if TreatNonEpisodesAsExtras is true).
    /// </summary>
    public bool SaveGenericExtras { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether extras should be saved as .strm files.
    /// </summary>
    public bool SaveExtrasAsStrm { get; init; }
}
