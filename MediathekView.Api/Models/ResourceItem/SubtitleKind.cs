namespace MediathekView.Api.Models.ResourceItem;

/// <summary>
/// What a subtitle is for.
/// </summary>
public enum SubtitleKind
{
    /// <summary>
    /// Everything that is said.
    /// </summary>
    Full,

    /// <summary>
    /// Everything that is said and heard, for people who are hard of hearing.
    /// </summary>
    HearingImpaired,

    /// <summary>
    /// Only what is said or written in another language than the soundtrack.
    /// </summary>
    Forced,
}
