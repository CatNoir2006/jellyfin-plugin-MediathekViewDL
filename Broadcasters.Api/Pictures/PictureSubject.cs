namespace Broadcasters.Api.Pictures;

/// <summary>
/// What a picture shows.
/// </summary>
public enum PictureSubject
{
    /// <summary>
    /// The episode, the film or the extra itself.
    /// </summary>
    Programme,

    /// <summary>
    /// The season it belongs to, or its series if the broadcaster has none for each season.
    /// </summary>
    Season,

    /// <summary>
    /// The series it belongs to.
    /// </summary>
    Series,
}
