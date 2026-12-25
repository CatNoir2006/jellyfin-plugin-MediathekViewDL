using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// One of the video tracks of an address. The playlists of arte have the same picture in several resolutions, the smallest first.
/// </summary>
/// <param name="Index">The index of the track among all tracks.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="Codec">The codec, as ffmpeg calls it.</param>
public sealed record VideoTrack(int Index, int? Height, string? Codec)
{
    /// <summary>
    /// Whether the settings want something else than the best track. That one ffmpeg takes by itself.
    /// </summary>
    /// <param name="settings">The quality settings.</param>
    /// <returns>True if the track has to be chosen.</returns>
    public static bool MustBeChosen(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.MaxHeight is not null || settings.SelectionOrder != QualitySelectionOrder.HighestToLowest;
    }

    /// <summary>
    /// Chooses the track that fits the settings best. If none does, the one that comes closest.
    /// </summary>
    /// <param name="tracks">The tracks, in the order of the address.</param>
    /// <param name="settings">The quality settings.</param>
    /// <returns>The track, or null if there is none.</returns>
    public static VideoTrack? Choose(IReadOnlyCollection<VideoTrack> tracks, BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(settings);

        var allowed = tracks.Where(track => !(track.Height > settings.MaxHeight)).ToList();
        if (allowed.Count == 0)
        {
            return tracks.OrderBy(track => track.Height).ThenByDescending(IsPlayedEverywhere).FirstOrDefault();
        }

        var wanted = allowed.Where(track => !(track.Height < settings.MinHeight)).ToList();
        var ordered = settings.SelectionOrder == QualitySelectionOrder.HighestToLowest || wanted.Count == 0
            ? (wanted.Count > 0 ? wanted : allowed).OrderByDescending(track => track.Height)
            : wanted.OrderBy(track => track.Height);
        return ordered.ThenByDescending(IsPlayedEverywhere).First();
    }

    private static bool IsPlayedEverywhere(VideoTrack track) => string.Equals(track.Codec, "h264", StringComparison.OrdinalIgnoreCase);
}
