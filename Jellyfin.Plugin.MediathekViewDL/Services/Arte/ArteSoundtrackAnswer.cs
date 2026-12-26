namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// The answer to what a playlist of arte starts with.
/// </summary>
/// <param name="Soundtrack">The soundtrack, or null if there is no such playlist.</param>
public sealed record ArteSoundtrackAnswer(ArteSoundtrack? Soundtrack);
