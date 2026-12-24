namespace Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

/// <summary>
/// Settings for accessibility features.
/// </summary>
public record AccessibilitySettings
{
    /// <summary>
    /// Gets a value indicating whether to allow downloading versions with audio descriptions.
    /// </summary>
    public bool AllowAudioDescription { get; init; }

    /// <summary>
    /// Gets a value indicating whether to allow downloading versions with sign language (Gebärdensprache).
    /// </summary>
    public bool AllowSignLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether to download versions in plain language ("klare Sprache"). Like
    /// audio description they are stored as an extra audio track ("Titel.[KS].deu.mka").
    /// </summary>
    public bool AllowClearLanguage { get; init; }
}
