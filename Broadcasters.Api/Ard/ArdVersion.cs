using System.Collections.Generic;
using MediathekView.Api.Models.ResourceItem;

namespace Broadcasters.Api.Ard;

/// <summary>
/// A version of a programme, as the player of the ARD Mediathek offers it.
/// </summary>
/// <param name="Language">The 3-letter ISO code of the soundtrack, "und" if the ARD only says that it is the original.</param>
/// <param name="HasAudioDescription">Whether the soundtrack has an audio description.</param>
/// <param name="HasSignLanguage">Whether the picture has sign language.</param>
/// <param name="HasClearLanguage">Whether speech is easier to understand ("klare Sprache").</param>
/// <param name="VideoUrls">The addresses of the video, the best quality first.</param>
public sealed record ArdVersion(string Language, bool HasAudioDescription, bool HasSignLanguage, bool HasClearLanguage, IReadOnlyList<VideoUrlDto> VideoUrls)
{
    /// <summary>
    /// Gets a value indicating whether it is the original in another language. The ARD does not dub into any other than German.
    /// </summary>
    public bool IsOriginal => Language != "deu";
}
