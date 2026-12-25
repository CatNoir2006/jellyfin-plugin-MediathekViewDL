using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// Gets the versions of arte programmes from arte itself. One entry in MediathekView is enough to find them all.
/// </summary>
public interface IArteVersionFinder
{
    /// <summary>
    /// Puts the versions arte names in place of the entries of its programmes. Entries of other channels stay as they are, and
    /// so do those of programmes arte has nothing for.
    /// </summary>
    /// <param name="groups">What the search found.</param>
    /// <param name="keepUnanswered">Whether to keep the entries of programmes arte could not be asked about. For a download they
    /// have to wait: MediathekView has other titles and languages, and the same episode would come once more with the next answer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="report">Gets how many programmes arte was asked about, and how many there are.</param>
    /// <returns>The groups.</returns>
    Task<IReadOnlyList<ResultGroupDto>> CompleteAsync(IReadOnlyList<ResultGroupDto> groups, bool keepUnanswered, CancellationToken cancellationToken, Action<int, int>? report = null);

    /// <summary>
    /// Adds the subtitles to a version of <see cref="CompleteAsync"/>. Only for those that are downloaded, as it takes
    /// further requests.
    /// </summary>
    /// <param name="entry">The version.</param>
    /// <param name="languages">The 3-letter ISO codes of the wanted languages, or null for all.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The version with its subtitles, German ones first, or null if they could not be read. Any other entry is returned
    /// as it is.</returns>
    Task<ResultItemDto?> AddSubtitlesAsync(ResultItemDto entry, IReadOnlySet<string>? languages, CancellationToken cancellationToken);
}
