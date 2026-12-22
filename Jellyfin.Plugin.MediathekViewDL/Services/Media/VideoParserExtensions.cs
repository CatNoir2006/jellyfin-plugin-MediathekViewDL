using System;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Extensions for <see cref="IVideoParser"/>.
/// </summary>
public static class VideoParserExtensions
{
    /// <summary>
    /// Parses an item that is downloaded by hand. No subscription names the series here, so the item itself
    /// has to say which one it belongs to; <see cref="VideoInfo.Topic"/> becomes the series folder.
    /// </summary>
    /// <param name="videoParser">The video parser.</param>
    /// <param name="item">The item.</param>
    /// <returns>The video info, or null if the title could not be parsed.</returns>
    public static VideoInfo? ParseSingleItem(this IVideoParser videoParser, ResultItemDto item)
    {
        ArgumentNullException.ThrowIfNull(videoParser);
        ArgumentNullException.ThrowIfNull(item);

        var videoInfo = videoParser.ParseVideoInfo(item.Topic, item.Title);
        if (videoInfo is null)
        {
            return null;
        }

        // A manual download takes one subtitle only, the same one the file name has to match.
        videoInfo.SubtitleType = item.GetSubtitle()?.Type;

        if (!ArteEpisodeUrl.TryApply(videoInfo, item.WebsiteUrl))
        {
            return videoInfo;
        }

        // arte lists all its series under one topic ("Fernsehfilme und Serien - Serien"). Used as the folder,
        // S01E01 of one series would be the same episode as S01E01 of the next one.
        videoInfo.Topic = ArteEpisodeUrl.GetSeriesName(videoInfo.Title) ?? videoInfo.Topic;

        var title = ArteEpisodeUrl.RemoveEpisodeCounter(videoInfo.Title);
        videoInfo.Title = title.Length > 0 ? title : videoInfo.Topic;
        return videoInfo;
    }
}
