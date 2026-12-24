using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Opens the database of the plugin.
/// </summary>
/// <remarks>
/// Not the factory of EF Core: that one asks for the path as soon as it is created. Jellyfin creates the channel and the subtitle
/// provider, which need the history, before the plugin itself, and the server would not start.
/// </remarks>
public sealed class PluginDbContextFactory : IDbContextFactory<MediathekViewDlDbContext>
{
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginDbContextFactory"/> class.
    /// </summary>
    /// <param name="loggerFactory">The logger factory.</param>
    public PluginDbContextFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    /// <inheritdoc />
    public MediathekViewDlDbContext CreateDbContext()
    {
        var folder = Plugin.Instance!.DataFolderPath;
        Directory.CreateDirectory(folder);
        return new MediathekViewDlDbContext(new DbContextOptionsBuilder<MediathekViewDlDbContext>()
            .UseLoggerFactory(_loggerFactory)
            .UseSqlite($"Data Source={Path.Combine(folder, "mediathek-dl.db")}")
            .Options);
    }
}
