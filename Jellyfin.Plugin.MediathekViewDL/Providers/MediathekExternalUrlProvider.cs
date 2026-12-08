using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Adds a link to the broadcaster's website (Mediathek) of an item, or a search link to MediathekViewWeb.
/// </summary>
public class MediathekExternalUrlProvider : IExternalUrlProvider
{
    /// <inheritdoc />
    public string Name => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.TryGetProviderId(MediathekProviderConstants.WebsiteUrlKey, out var websiteUrl)
            && Uri.TryCreate(websiteUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            yield return uri.AbsoluteUri;
            yield break;
        }

        // Items without a website URL (e.g. series or older entries) link to a MediathekViewWeb search.
        string? query = null;
        if (item is Series && item.TryGetProviderId(MediathekProviderConstants.TopicKey, out var topic))
        {
            query = "#" + topic;
        }
        else if (item.HasProviderId(MediathekProviderConstants.IdKey) && !string.IsNullOrWhiteSpace(item.Name))
        {
            query = item.Name;
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            yield return MediathekProviderConstants.WebSearchBaseUrl + Uri.EscapeDataString(query);
        }
    }
}
