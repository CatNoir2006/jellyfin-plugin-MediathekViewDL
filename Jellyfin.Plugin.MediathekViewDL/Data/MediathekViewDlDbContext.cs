using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// Database context for the MediathekViewDL plugin.
/// </summary>
public class MediathekViewDlDbContext : DbContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekViewDlDbContext"/> class.
    /// </summary>
    /// <param name="options">The options for this context.</param>
    public MediathekViewDlDbContext(DbContextOptions<MediathekViewDlDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Gets or sets the episodes and films in the download history.
    /// </summary>
    public DbSet<HistoryEpisode> Episodes { get; set; } = null!;

    /// <summary>
    /// Gets or sets their versions.
    /// </summary>
    public DbSet<HistoryVersion> Versions { get; set; } = null!;

    /// <summary>
    /// Gets or sets the files of the versions.
    /// </summary>
    public DbSet<HistoryFile> Files { get; set; } = null!;

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

        // As text, so that a new value in the middle does not change the meaning of what is stored.
        configurationBuilder.Properties<GroupKeyOrigin>().HaveConversion<string>();
        configurationBuilder.Properties<VideoKind>().HaveConversion<string>();
        configurationBuilder.Properties<FileType>().HaveConversion<string>();
        configurationBuilder.Properties<HistoryFileOrigin>().HaveConversion<string>();
    }
}
