namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// What the title of an extracted audio track says it is, so Jellyfin tells an audio description or a
/// clear-language track apart from the normal one in the same language.
/// </summary>
public static class AudioTrackTitle
{
    /// <summary>
    /// Gets the title for a version's audio track.
    /// </summary>
    /// <param name="videoInfo">The version.</param>
    /// <returns>"Audiodeskription", "Klare Sprache", or <see langword="null"/> for a normal track.</returns>
    public static string? For(VideoInfo videoInfo)
    {
        if (videoInfo.HasAudiodescription)
        {
            return "Audiodeskription";
        }

        return videoInfo.HasClearLanguage ? "Klare Sprache" : null;
    }
}
