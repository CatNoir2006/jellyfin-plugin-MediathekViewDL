using Jellyfin.Plugin.MediathekViewDL.Data;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

internal static class HistoryTestExtensions
{
    /// <summary>
    /// Writes down every file with its version: origin, address, entry, path, title and language.
    /// </summary>
    public static IEnumerable<string> Describe(this HistoryEpisode episode) =>
        from version in episode.Versions
        from file in version.Files
        select $"{file.Origin} {file.Url ?? "-"} {version.ItemId ?? "-"} {file.Path ?? "-"} {episode.Title ?? "-"} {version.Language ?? "-"}";
}
