using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Factory for creating <see cref="MediaMetadata"/> instances from API result items.
/// </summary>
public static class MediaMetadataFactory
{
    /// <summary>
    /// Creates a <see cref="MediaMetadata"/> from the given result item and the download URL
    /// that was actually used (or will be used) for the download.
    /// </summary>
    /// <param name="item">The result item from the MediathekView API.</param>
    /// <param name="downloadUrl">The URL that was selected for the download.</param>
    /// <param name="subtitleUrl">The optional URL of the preferred subtitle.</param>
    /// <param name="videoInfo">The optional parsed video info that contains the season/episode
    /// numbers extracted from the title. When <c>null</c> the season/episode fields stay empty.</param>
    /// <returns>The populated <see cref="MediaMetadata"/> instance.</returns>
    public static MediaMetadata Create(
        ResultItemDto item,
        string downloadUrl,
        string? subtitleUrl = null,
        VideoInfo? videoInfo = null)
    {
        var videoUrls = item.VideoUrls
            .Select(v => v.Url)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .ToList();

        return new MediaMetadata
        {
            Id = item.Id,
            DownloadUrl = downloadUrl,
            VideoUrls = videoUrls,
            SubtitleUrl = subtitleUrl,
            OriginalTitle = item.Title,
            OriginalTopic = item.Topic,
            SeasonNumber = videoInfo?.SeasonNumber,
            EpisodeNumber = videoInfo?.EpisodeNumber,
            AbsoluteEpisodeNumber = videoInfo?.AbsoluteEpisodeNumber,
            Description = item.Description,
            Channel = string.IsNullOrWhiteSpace(item.Channel) ? null : item.Channel,
            Timestamp = item.Timestamp == default ? null : item.Timestamp,
            DurationSeconds = item.Duration > TimeSpan.Zero ? (long)item.Duration.TotalSeconds : null,
            WebsiteUrl = item.WebsiteUrl,
        };
    }
}
