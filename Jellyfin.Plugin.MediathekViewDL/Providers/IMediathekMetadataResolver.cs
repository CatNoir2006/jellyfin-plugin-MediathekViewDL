using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Resolves MediathekViewWeb metadata for library items.
/// </summary>
public interface IMediathekMetadataResolver
{
    /// <summary>
    /// Resolves the metadata of an episode or movie. The following sources are tried in order:
    /// <list type="number">
    /// <item>The result of the download stored in the file, unless the user assigned another item.</item>
    /// <item>The ID from the download history (by file path) or the item's provider IDs, looked up via the API.</item>
    /// <item>The metadata embedded into the file by an older plugin version.</item>
    /// <item>A search in the MediathekViewWeb API (only if <see cref="MediathekItemLookup.AllowSearch"/> is set).</item>
    /// </list>
    /// </summary>
    /// <param name="lookup">The lookup information.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The metadata, or <c>null</c> if nothing was found.</returns>
    Task<MediathekItemMetadata?> ResolveItemAsync(MediathekItemLookup lookup, CancellationToken cancellationToken);

    /// <summary>
    /// Searches the MediathekViewWeb API for entries matching the lookup information, best match first.
    /// </summary>
    /// <param name="lookup">The lookup information.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching entries.</returns>
    Task<IReadOnlyList<MediathekItemMetadata>> SearchItemsAsync(MediathekItemLookup lookup, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves the topic and channel of a series. The following sources are tried in order:
    /// the download history of files inside the series folder (looked up via the API), the metadata embedded
    /// into files inside the series folder and a topic search in the MediathekViewWeb API.
    /// </summary>
    /// <param name="name">The current name of the series.</param>
    /// <param name="path">The path of the series folder.</param>
    /// <param name="providerIds">The provider IDs of the series.</param>
    /// <param name="allowSearch">Whether a search in the MediathekViewWeb API may be performed.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The series metadata, or <c>null</c> if nothing was found.</returns>
    Task<MediathekSeriesMetadata?> ResolveSeriesAsync(string? name, string? path, IReadOnlyDictionary<string, string> providerIds, bool allowSearch, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the pages of the newest programmes the plugin has loaded into a folder.
    /// </summary>
    /// <param name="directory">The folder of a series or season.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The addresses at the broadcaster, a few at most.</returns>
    Task<IReadOnlyList<string>> ResolvePagesAsync(string? directory, CancellationToken cancellationToken);

    /// <summary>
    /// Searches the MediathekViewWeb API for topics matching the given name, best match first.
    /// </summary>
    /// <param name="name">The series name.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching topics.</returns>
    Task<IReadOnlyList<MediathekSeriesMetadata>> SearchSeriesAsync(string? name, CancellationToken cancellationToken);
}
