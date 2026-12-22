using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// A source of facts about MediathekView entries.
/// </summary>
public interface IEnricher
{
    /// <summary>
    /// Gets the kind of source, which decides whose facts win.
    /// </summary>
    FactSource Source { get; }

    /// <summary>
    /// Reads what the source knows about an entry. It only states what it knows and leaves out the rest.
    /// </summary>
    /// <param name="context">The entry and what is already known about it.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The facts, or null if the source knows nothing about the entry.</returns>
    Task<EntryFacts?> EnrichAsync(EnrichmentContext context, CancellationToken cancellationToken);
}
