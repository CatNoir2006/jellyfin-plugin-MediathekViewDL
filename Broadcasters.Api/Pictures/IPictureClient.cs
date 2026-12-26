using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// Asks a broadcaster for its pictures.
/// </summary>
public interface IPictureClient
{
    /// <summary>
    /// Gets the programme of a page.
    /// </summary>
    /// <param name="websiteUrl">The address of the page.</param>
    /// <returns>The ID, or null if the page is not from this broadcaster.</returns>
    string? GetProgramme(string? websiteUrl);

    /// <summary>
    /// Gets the pictures, the best one for each use first.
    /// </summary>
    /// <param name="programme">The programme, see <see cref="GetProgramme"/>.</param>
    /// <param name="subject">Whether to get those of the programme itself, of its season or of its series.</param>
    /// <param name="season">The number of the season, for <see cref="PictureSubject.Season"/>.</param>
    /// <param name="maxSize">How many pixels the longer side may have at most.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The pictures, none if the page is gone or has none.</returns>
    /// <exception cref="System.Net.Http.HttpRequestException">The broadcaster did not answer, and would not for another page, either.</exception>
    Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken);
}
