namespace Broadcasters.Api.Pictures;

/// <summary>
/// What a picture is made for.
/// </summary>
public enum PictureKind
{
    /// <summary>
    /// A poster, higher than wide or square.
    /// </summary>
    Poster,

    /// <summary>
    /// A wide picture with the name of the series or film on it.
    /// </summary>
    Titled,

    /// <summary>
    /// A wide picture without a name.
    /// </summary>
    Scene,

    /// <summary>
    /// The name of the series on a transparent background.
    /// </summary>
    Logo,
}
