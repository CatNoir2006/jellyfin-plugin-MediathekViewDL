using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.History;

/// <summary>
/// Creates what is added to the download history.
/// </summary>
public static class HistoryEpisodeFactory
{
    /// <summary>
    /// Creates the entry of a finished download.
    /// </summary>
    /// <param name="job">The download.</param>
    /// <param name="subscriptionId">The subscription, or null for a download by hand.</param>
    /// <param name="missingPaths">The files the broadcaster does not have, or null.</param>
    /// <returns>The episode or film with the downloaded version, and those it was taken instead of.</returns>
    public static HistoryEpisode OfDownload(DownloadJob job, Guid? subscriptionId, IReadOnlySet<string>? missingPaths = null)
    {
        ArgumentNullException.ThrowIfNull(job);

        var files = job.DownloadItems
            .Where(item => missingPaths?.Contains(item.DestinationPath) != true)
            .Select(item => (job.ItemId, File: CreateFile(HistoryFileOrigin.Downloaded, item.DestinationPath, item.SourceUrl)));
        var replaced = job.ReplacedItems.Select(item => (item.ItemId, File: CreateFile(HistoryFileOrigin.Replaced, null, item.VideoUrl)));
        return Create(job.Group, job.ItemInfo, job.Title, job.MediaMetadata?.Timestamp, subscriptionId, files.Concat(replaced));
    }

    /// <summary>
    /// Creates the entry of a version whose file already was in the library.
    /// </summary>
    /// <param name="version">The version.</param>
    /// <param name="path">The path of the file.</param>
    /// <param name="subscriptionId">The subscription.</param>
    /// <returns>The episode or film with this version.</returns>
    public static HistoryEpisode OfLibrary(PlannedVersion version, string path, Guid subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(version);

        return Create(version, subscriptionId, [(version.Entry.Id, CreateFile(HistoryFileOrigin.Library, path, null))]);
    }

    /// <summary>
    /// Creates the entry of a version of MediathekView that another one of arte was taken instead of.
    /// </summary>
    /// <param name="version">The version of arte.</param>
    /// <param name="replaced">The entry of MediathekView.</param>
    /// <param name="subscriptionId">The subscription.</param>
    /// <returns>The episode or film with the version that was not downloaded.</returns>
    public static HistoryEpisode OfReplaced(PlannedVersion version, ResultItemDto replaced, Guid subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(replaced);

        return Create(version, subscriptionId, [(replaced.Id, CreateFile(HistoryFileOrigin.Replaced, null, replaced.GetAddress()))]);
    }

    private static HistoryEpisode Create(PlannedVersion version, Guid subscriptionId, IEnumerable<(string ItemId, HistoryFile File)> files) =>
        Create(version.Group, version.Plan.ToVideoInfo(), version.Plan.Title, version.Entry.Timestamp, subscriptionId, files);

    private static HistoryEpisode Create(GroupKey? group, VideoInfo info, string title, DateTimeOffset? broadcastAt, Guid? subscriptionId, IEnumerable<(string ItemId, HistoryFile File)> files)
    {
        // A key the plugin made up can be another in the next run.
        var key = group?.Origin is null or GroupKeyOrigin.Derived ? null : group;
        return new HistoryEpisode
        {
            SubscriptionId = subscriptionId,
            GroupKey = key?.Value,
            GroupKeyOrigin = key?.Origin,
            Kind = info.IsTrailer ? VideoKind.Trailer : info.IsInterview ? VideoKind.Interview : VideoKind.Programme,
            PartNumber = info.PartNumber,
            SeriesName = NullIfEmpty(info.Topic),
            Title = NullIfEmpty(title),
            SeasonNumber = info.SeasonNumber,
            EpisodeNumber = info.EpisodeNumber,
            AbsoluteEpisodeNumber = info.AbsoluteEpisodeNumber,
            BroadcastAt = broadcastAt == default(DateTimeOffset) ? null : broadcastAt?.UtcDateTime,
            Versions = files
                .GroupBy(file => file.ItemId, file => file.File)
                .Select(version => new HistoryVersion
                {
                    ItemId = NullIfEmpty(version.Key),
                    Language = NullIfEmpty(info.Language),
                    HasAudiodescription = info.HasAudiodescription,
                    HasSignLanguage = info.HasSignLanguage,
                    HasClearLanguage = info.HasClearLanguage,
                    Files = version.ToList(),
                })
                .ToList(),
        };
    }

    private static HistoryFile CreateFile(HistoryFileOrigin origin, string? path, string? url) => new()
    {
        Origin = origin,
        Path = NullIfEmpty(path),
        Type = GetFileType(path),
        Url = NullIfEmpty(url),
        CreatedAt = DateTime.UtcNow,
    };

    private static FileType? GetFileType(string? path) => string.IsNullOrEmpty(path) ? null : Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".MKA" => FileType.Audio,
        ".STRM" => FileType.Strm,
        ".VTT" or ".TTML" or ".SRT" => FileType.Subtitle,

        // By hand, the user can choose any name.
        _ => FileType.Video,
    };

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
