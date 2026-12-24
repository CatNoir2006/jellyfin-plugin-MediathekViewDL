using Jellyfin.Plugin.MediathekViewDL.Data;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// A database in a temporary folder.
/// </summary>
internal sealed class HistoryDatabase : IDbContextFactory<MediathekViewDlDbContext>, IDisposable
{
    public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("history");

    public string FilePath => Path.Combine(Folder.FullName, "mediathek-dl.db");

    public MediathekViewDlDbContext CreateDbContext() => Open(FilePath);

    public static MediathekViewDlDbContext Open(string path) => new(new DbContextOptionsBuilder<MediathekViewDlDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);

    public void Dispose() => Folder.Delete(recursive: true);
}
