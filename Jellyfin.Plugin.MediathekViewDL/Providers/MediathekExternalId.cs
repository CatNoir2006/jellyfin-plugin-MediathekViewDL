using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// The MediathekViewWeb ID of episodes and movies. Shown and editable in the Jellyfin metadata editor.
/// </summary>
public class MediathekExternalId : IExternalId
{
    /// <inheritdoc />
    public string ProviderName => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public string Key => MediathekProviderConstants.IdKey;

    /// <inheritdoc />
    public ExternalIdMediaType? Type => null;

    /// <inheritdoc />
    public bool Supports(IHasProviderIds item)
    {
        return item is Episode or Movie;
    }
}
