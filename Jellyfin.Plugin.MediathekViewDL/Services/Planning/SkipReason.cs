namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// Why a subscription does not want a version.
/// </summary>
public enum SkipReason
{
    /// <summary>
    /// Not even a title is known.
    /// </summary>
    NoTitle,

    /// <summary>
    /// It was not broadcast on one of the selected weekdays.
    /// </summary>
    Weekday,

    /// <summary>
    /// It has an audio description.
    /// </summary>
    AudioDescription,

    /// <summary>
    /// It has sign language.
    /// </summary>
    SignLanguage,

    /// <summary>
    /// It has clear language.
    /// </summary>
    ClearLanguage,

    /// <summary>
    /// Its language is not one of the selected ones.
    /// </summary>
    Language,

    /// <summary>
    /// It is no episode, and the subscription wants nothing else.
    /// </summary>
    NoEpisode,

    /// <summary>
    /// It is a trailer.
    /// </summary>
    Trailer,

    /// <summary>
    /// It is an interview.
    /// </summary>
    Interview,

    /// <summary>
    /// It is any other extra.
    /// </summary>
    Extra,
}
