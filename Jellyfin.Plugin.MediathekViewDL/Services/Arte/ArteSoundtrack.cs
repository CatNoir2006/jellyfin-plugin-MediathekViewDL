namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// The soundtrack a playlist of arte starts with.
/// </summary>
/// <param name="Language">The 3-letter ISO code of the language, "und" if arte does not name one.</param>
/// <param name="IsOriginal">Whether it is the original, not a dubbed version.</param>
/// <param name="HasAudioDescription">Whether it has an audio description.</param>
public sealed record ArteSoundtrack(string Language, bool IsOriginal, bool HasAudioDescription);
