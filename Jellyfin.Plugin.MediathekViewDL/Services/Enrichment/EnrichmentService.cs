using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <inheritdoc />
public class EnrichmentService : IEnrichmentService
{
    private readonly IReadOnlyList<IEnricher> _enrichers;
    private readonly ILogger<EnrichmentService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentService"/> class.
    /// </summary>
    /// <param name="enrichers">The sources.</param>
    /// <param name="logger">The logger.</param>
    public EnrichmentService(IEnumerable<IEnricher> enrichers, ILogger<EnrichmentService> logger)
    {
        // From the lowest source to the highest, so that each one can build on what is already known.
        _enrichers = enrichers.OrderBy(enricher => enricher.Source).ToList();
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EnrichedGroup>> EnrichAsync(ResultGroupDto group, string? seriesName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(group);

        var described = new List<EnrichedGroup>();
        foreach (var entry in group.Versions)
        {
            var known = EntryFacts.Empty;
            foreach (var enricher in _enrichers)
            {
                var found = await AskAsync(enricher, new EnrichmentContext(group, entry, seriesName, known), cancellationToken).ConfigureAwait(false);
                known = found is null ? known : known.MergeWith(found);
            }

            described.Add(new EnrichedGroup { GroupId = group.GroupId, Episode = known.Episode, Versions = [new EnrichedVersion(entry, known.Version)] });
        }

        return described
            .GroupBy(version => version.Episode.Role)
            .Select(versions => versions.Aggregate((first, second) => first.MergeWith(second)))
            .ToList();
    }

    private async Task<EntryFacts?> AskAsync(IEnricher enricher, EnrichmentContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await enricher.EnrichAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "{Enricher} failed for '{Title}' (ID: {Id}), going on without it.", enricher.GetType().Name, context.Entry.Title, context.Entry.Id);
            return null;
        }
    }
}
