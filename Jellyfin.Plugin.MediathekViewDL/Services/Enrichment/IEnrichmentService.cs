using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Collects what all sources know about an episode or film and its versions.
/// </summary>
public interface IEnrichmentService
{
    /// <summary>
    /// Asks all sources about a group.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="seriesName">The name of the series, if the caller knows it better than the topic, otherwise null.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The group with all facts. Entries that are no versions of each other, such as an episode and its
    /// trailer, become groups of their own, see <see cref="VideoRole"/>.
    /// </returns>
    Task<IReadOnlyList<EnrichedGroup>> EnrichAsync(ResultGroupDto group, string? seriesName, CancellationToken cancellationToken);
}
