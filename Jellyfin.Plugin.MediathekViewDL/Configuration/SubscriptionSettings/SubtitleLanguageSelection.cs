namespace Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

/// <summary>
/// Which subtitles are loaded if there are some in several languages.
/// </summary>
public enum SubtitleLanguageSelection
{
    /// <summary>
    /// German and the languages of the soundtracks. This is the default.
    /// </summary>
    GermanAndAudio = 0,

    /// <summary>
    /// Only German.
    /// </summary>
    German = 1,

    /// <summary>
    /// Every language there is.
    /// </summary>
    All = 2
}
