using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Extensions for <see cref="IVideoQualitySelector"/>.
/// </summary>
public static class VideoQualitySelectorExtensions
{
    /// <summary>
    /// Selects the address of an entry that fits the settings best.
    /// </summary>
    /// <param name="selector">The selector.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="settings">The quality settings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The address, or null if none fits.</returns>
    public static async Task<string?> SelectBestUrlAsync(this IVideoQualitySelector selector, ResultItemDto entry, BaseDownloadSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(entry);

        var candidates = await selector.GetOrderedCandidatesAsync(entry.VideoUrls, settings, cancellationToken).ConfigureAwait(false);
        return candidates.Count > 0 ? candidates[0].Url : null;
    }
}
