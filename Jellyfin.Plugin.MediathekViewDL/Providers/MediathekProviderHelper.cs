using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Helper methods shared by the MediathekViewWeb metadata providers.
/// </summary>
internal static class MediathekProviderHelper
{
    /// <summary>
    /// Provider IDs of the main metadata providers. When an item already has one of them, another provider
    /// identified it and the (comparatively expensive) MediathekViewWeb search is skipped.
    /// </summary>
    private static readonly string[] _foreignProviderIds =
    [
        nameof(MetadataProvider.Tmdb),
        nameof(MetadataProvider.Imdb),
        nameof(MetadataProvider.Tvdb),
    ];

    /// <summary>
    /// Determines whether the item was already identified by another main metadata provider.
    /// </summary>
    /// <param name="providerIds">The provider IDs of the item.</param>
    /// <returns><c>true</c> if a provider ID of TMDB, IMDb or TheTVDB is present.</returns>
    public static bool HasForeignProviderId(IReadOnlyDictionary<string, string>? providerIds)
    {
        return providerIds is not null
            && _foreignProviderIds.Any(key => providerIds.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value));
    }

    /// <summary>
    /// Creates a case-insensitive copy of the given provider IDs.
    /// </summary>
    /// <param name="providerIds">The provider IDs, may be null.</param>
    /// <returns>The copy.</returns>
    public static IReadOnlyDictionary<string, string> Copy(IDictionary<string, string>? providerIds)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (providerIds is not null)
        {
            foreach (var (key, value) in providerIds)
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// Applies the resolved metadata to a Jellyfin item.
    /// </summary>
    /// <param name="item">The item to fill.</param>
    /// <param name="metadata">The resolved metadata.</param>
    /// <param name="useBroadcastDate">Whether the broadcast date is used as premiere date and production year.
    /// This is true for episodes; for movies the broadcast date is not the release date, so it is not applied.</param>
    public static void Apply(BaseItem item, MediathekItemMetadata metadata, bool useBroadcastDate)
    {
        item.Name = metadata.Name;
        item.Overview = metadata.Description;

        if (useBroadcastDate && metadata.Timestamp is { } timestamp)
        {
            item.PremiereDate = timestamp.UtcDateTime;
            item.ProductionYear = timestamp.Year;
        }

        if (!string.IsNullOrWhiteSpace(metadata.Channel))
        {
            item.Studios = [metadata.Channel];
        }

        SetProviderIds(item, metadata);
    }

    /// <summary>
    /// Sets the MediathekViewWeb provider IDs (ID and website URL) on an item or search result.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="metadata">The resolved metadata.</param>
    public static void SetProviderIds(IHasProviderIds item, MediathekItemMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(metadata.Id))
        {
            item.TrySetProviderId(MediathekProviderConstants.IdKey, metadata.Id);
        }

        if (!string.IsNullOrWhiteSpace(metadata.WebsiteUrl))
        {
            item.TrySetProviderId(MediathekProviderConstants.WebsiteUrlKey, metadata.WebsiteUrl);
        }
    }

    /// <summary>
    /// Creates a search result for the Jellyfin "Identify" dialog.
    /// </summary>
    /// <param name="metadata">The resolved metadata.</param>
    /// <returns>The search result.</returns>
    public static RemoteSearchResult ToSearchResult(MediathekItemMetadata metadata)
    {
        var name = string.IsNullOrWhiteSpace(metadata.Channel) ? metadata.Name : $"{metadata.Name} ({metadata.Channel})";
        var result = new RemoteSearchResult
        {
            Name = name,
            Overview = metadata.Description,
            PremiereDate = metadata.Timestamp?.UtcDateTime,
            ProductionYear = metadata.Timestamp?.Year,
            IndexNumber = metadata.EpisodeNumber,
            ParentIndexNumber = metadata.SeasonNumber,
            SearchProviderName = MediathekProviderConstants.ProviderName,
        };
        SetProviderIds(result, metadata);
        return result;
    }
}
