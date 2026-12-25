using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.MediathekViewDL.Data;

/// <summary>
/// A version of an episode or film in the download history: one entry of MediathekView or one version of arte.
/// </summary>
[Index(nameof(ItemId))]
public class HistoryVersion
{
    /// <summary>
    /// Gets or sets the unique identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the episode.
    /// </summary>
    public int EpisodeId { get; set; }

    /// <summary>
    /// Gets or sets the episode.
    /// </summary>
    public HistoryEpisode? Episode { get; set; }

    /// <summary>
    /// Gets or sets the identifier of the entry. MediathekView can give the same video another one later.
    /// </summary>
    public string? ItemId { get; set; }

    /// <summary>
    /// Gets or sets the 3-letter ISO code of the language.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// Gets or sets whether it has an audio description.
    /// </summary>
    public bool? HasAudiodescription { get; set; }

    /// <summary>
    /// Gets or sets whether it has sign language.
    /// </summary>
    public bool? HasSignLanguage { get; set; }

    /// <summary>
    /// Gets or sets whether it has clear language.
    /// </summary>
    public bool? HasClearLanguage { get; set; }

    /// <summary>
    /// Gets the files.
    /// </summary>
    public ICollection<HistoryFile> Files { get; init; } = [];
}
