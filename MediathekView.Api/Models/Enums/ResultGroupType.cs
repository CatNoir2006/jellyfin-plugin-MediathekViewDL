namespace MediathekView.Api.Models.Enums;

/// <summary>
/// Specifies what a group of versions is.
/// </summary>
public enum ResultGroupType
{
    /// <summary>
    /// An episode of a series.
    /// </summary>
    Episode,

    /// <summary>
    /// A film.
    /// </summary>
    Movie,

    /// <summary>
    /// A trailer.
    /// </summary>
    Trailer,

    /// <summary>
    /// An interview.
    /// </summary>
    Interview,

    /// <summary>
    /// Any other extra, for example a making-of.
    /// </summary>
    Extra,
}
