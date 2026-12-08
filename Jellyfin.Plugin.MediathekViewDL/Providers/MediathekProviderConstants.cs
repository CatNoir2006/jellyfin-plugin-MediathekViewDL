namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Constants shared by the MediathekViewWeb metadata providers.
/// </summary>
public static class MediathekProviderConstants
{
    /// <summary>
    /// The name of the metadata provider as shown in the Jellyfin library settings.
    /// </summary>
    public const string ProviderName = "MediathekViewWeb";

    /// <summary>
    /// The provider ID key that stores the MediathekViewWeb ID of an item.
    /// Matches the <c>uniqueid type</c> written into the .nfo files by the plugin.
    /// </summary>
    public const string IdKey = "MediathekView";

    /// <summary>
    /// The provider ID key that stores the broadcaster's website URL of an item.
    /// </summary>
    public const string WebsiteUrlKey = "MediathekViewUrl";

    /// <summary>
    /// The provider ID key that stores the MediathekViewWeb topic (series name) of a series.
    /// Episodes receive it via the series provider IDs and use it to search for their entry.
    /// </summary>
    public const string TopicKey = "MediathekViewTopic";

    /// <summary>
    /// The default order of the providers. Higher values run later, so MediathekViewWeb acts as a fallback
    /// that only fills fields other providers (e.g. TMDB) left empty.
    /// </summary>
    public const int DefaultOrder = 100;

    /// <summary>
    /// The language of the metadata returned by MediathekViewWeb.
    /// </summary>
    public const string ResultLanguage = "de";

    /// <summary>
    /// The base URL of the MediathekViewWeb web interface, used to build search links.
    /// </summary>
    public const string WebSearchBaseUrl = "https://mediathekviewweb.de/#query=";
}
