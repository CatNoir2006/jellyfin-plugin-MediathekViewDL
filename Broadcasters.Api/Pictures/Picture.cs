namespace Broadcasters.Api.Pictures;

/// <summary>
/// A picture a broadcaster has.
/// </summary>
/// <param name="Url">The address.</param>
/// <param name="Kind">What it can be used for.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels, or null if the broadcaster does not say it.</param>
public sealed record Picture(string Url, PictureKind Kind, int Width, int? Height);
