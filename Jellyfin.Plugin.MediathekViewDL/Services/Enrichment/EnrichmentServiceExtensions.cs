using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Extensions for <see cref="IEnrichmentService"/>.
/// </summary>
public static class EnrichmentServiceExtensions
{
    /// <summary>
    /// Describes an item that is downloaded by hand. No subscription names the series here, so the item itself
    /// has to say which one it belongs to; <see cref="VideoInfo.Topic"/> becomes the series folder.
    /// </summary>
    /// <param name="enrichmentService">The enrichment service.</param>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The video info, or null if not even a title is known.</returns>
    public static async Task<VideoInfo?> DescribeSingleItemAsync(this IEnrichmentService enrichmentService, ResultItemDto item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(enrichmentService);
        ArgumentNullException.ThrowIfNull(item);

        var groups = await enrichmentService.EnrichAsync(ResultGroupDto.FromSingleVersion(item), null, cancellationToken).ConfigureAwait(false);
        var videoInfo = groups.Single().ToVideoInfo(item);
        if (videoInfo is not null)
        {
            // A manual download takes one subtitle only, the same one the file name has to match.
            videoInfo.SubtitleType = item.GetSubtitle()?.Type;
        }

        return videoInfo;
    }
}
