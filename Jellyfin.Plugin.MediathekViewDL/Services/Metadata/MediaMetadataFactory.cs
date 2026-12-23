using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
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
    /// <param name="plan">The optional plan: the title, the numbers and the version as they are saved. When
    /// <c>null</c> these fields stay empty.</param>
    /// <returns>The populated <see cref="MediaMetadata"/> instance.</returns>
    public static MediaMetadata Create(
        ResultItemDto item,
        string downloadUrl,
        string? subtitleUrl = null,
        DownloadPlan? plan = null)
    {
        var videoUrls = item.VideoUrls
            .Select(v => v.Url)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct()
            .ToList();

        return new MediaMetadata
        {
            Id = item.Id,
            DownloadUrl = downloadUrl,
            VideoUrls = videoUrls,
            SubtitleUrl = subtitleUrl,
            OriginalTitle = item.Title,
            OriginalTopic = item.Topic,

            // The NFO file and Jellyfin's metadata search show the same title.
            Title = plan?.ShownTitle,
            SeriesName = plan?.SeriesName,
            Kind = plan?.Kind.ToString(),
            PartNumber = plan?.PartNumber,
            Language = plan?.Language,
            HasAudiodescription = plan?.HasAudiodescription,
            HasSignLanguage = plan?.HasSignLanguage,
            HasClearLanguage = plan?.HasClearLanguage,
            SeasonNumber = plan?.SeasonNumber,
            EpisodeNumber = plan?.EpisodeNumber,
            AbsoluteEpisodeNumber = plan?.AbsoluteEpisodeNumber,
            Description = item.Description,
            Channel = string.IsNullOrWhiteSpace(item.Channel) ? null : item.Channel,
            Timestamp = item.Timestamp == default ? null : item.Timestamp,
            DurationSeconds = item.Duration > TimeSpan.Zero ? (long)item.Duration.TotalSeconds : null,
            WebsiteUrl = item.WebsiteUrl,
        };
    }
}
