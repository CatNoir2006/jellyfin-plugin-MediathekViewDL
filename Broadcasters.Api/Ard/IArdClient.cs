using System.Threading;
using System.Threading.Tasks;

namespace Broadcasters.Api.Ard;

/// <summary>
/// Asks the ARD Mediathek itself, what its own website asks.
/// </summary>
public interface IArdClient
{
    /// <summary>
    /// Gets what the page of a programme says about it.
    /// </summary>
    /// <param name="programme">The ID of the page, see <see cref="ArdPageUrl.GetProgramme"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The programme, or null if there was no answer that can be read. A page that does not exist has no versions.</returns>
    /// <exception cref="BroadcasterBusyException">The ARD was asked too often.</exception>
    /// <exception cref="AgeRestrictionException">The ARD does not show it by day.</exception>
    Task<ArdProgramme?> GetProgrammeAsync(string programme, CancellationToken cancellationToken);
}
