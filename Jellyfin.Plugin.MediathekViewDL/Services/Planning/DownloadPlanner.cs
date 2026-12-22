using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// Applies the settings of a subscription: which versions it wants, what they are and how they are saved.
/// This is the only place that does so.
/// </summary>
public static class DownloadPlanner
{
    /// <summary>
    /// Plans all versions of an episode or film.
    /// </summary>
    /// <param name="group">The group with everything that is known about it.</param>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The plan.</returns>
    public static GroupPlan Plan(EnrichedGroup group, Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(subscription);

        var planned = new List<PlannedVersion>();
        var skipped = new List<SkippedVersion>();
        foreach (var entry in group.Versions.Select(version => version.Entry))
        {
            var videoInfo = Describe(group, entry, subscription);
            if (videoInfo is null)
            {
                skipped.Add(new SkippedVersion(entry, SkipReason.NoTitle, "the title could not be read"));
            }
            else if (FindSkipReason(videoInfo, entry, subscription) is { } skip)
            {
                skipped.Add(new SkippedVersion(entry, skip.Reason, skip.Text));
            }
            else
            {
                planned.Add(new PlannedVersion(entry, CreatePlan(videoInfo, subscription)));
            }
        }

        return new GroupPlan(group.Key, planned, skipped);
    }

    /// <summary>
    /// Plans a video that is downloaded by hand. No subscription, so everything is as by default, and always the
    /// whole video.
    /// </summary>
    /// <param name="videoInfo">The video.</param>
    /// <returns>The plan.</returns>
    public static DownloadPlan PlanManualDownload(VideoInfo videoInfo)
    {
        ArgumentNullException.ThrowIfNull(videoInfo);

        return CreatePlan(videoInfo, new Subscription { Name = videoInfo.Topic }) with { FileType = FileType.Video };
    }

    /// <summary>
    /// Plans how a video is saved, without asking whether the subscription wants it.
    /// </summary>
    /// <param name="videoInfo">The video, described the way the subscription wants it.</param>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The plan.</returns>
    internal static DownloadPlan CreatePlan(VideoInfo videoInfo, Subscription subscription)
    {
        var metadata = subscription.Metadata;
        return new DownloadPlan
        {
            Kind = GetKind(videoInfo, subscription.Series),
            SeriesName = subscription.Name,
            Title = videoInfo.Title,
            FileTitle = AppendFileNameSuffix(videoInfo.Title, metadata.FileNameSuffix),
            FileNumber = GetFileNumber(videoInfo, metadata),
            NfoTitle = GetNfoTitle(videoInfo, metadata),
            SeasonNumber = videoInfo.SeasonNumber,
            EpisodeNumber = videoInfo.EpisodeNumber,
            AbsoluteEpisodeNumber = videoInfo.AbsoluteEpisodeNumber,
            PartNumber = videoInfo.PartNumber,
            SeasonFolder = GetSeasonFolder(videoInfo, subscription),
            Language = videoInfo.Language,
            HasAudiodescription = videoInfo.HasAudiodescription,
            HasSignLanguage = videoInfo.HasSignLanguage,
            HasClearLanguage = videoInfo.HasClearLanguage,
            IsTrailer = videoInfo.IsTrailer,
            IsInterview = videoInfo.IsInterview,
            SubtitleType = videoInfo.SubtitleType,
            FileType = GetFileType(videoInfo, subscription),
            DownloadDirectory = string.IsNullOrWhiteSpace(subscription.Download.DownloadPath) ? null : subscription.Download.DownloadPath,
            AlwaysCreateSubfolder = subscription.Download.AlwaysCreateSubfolder,
        };
    }

    /// <summary>
    /// Tells whether an item was broadcast on one of the selected weekdays, German local time.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="weekdays">The selected weekdays; null or empty means every day.</param>
    /// <returns>True when the item passes.</returns>
    internal static bool IsOnSelectedWeekday(ResultItemDto item, IReadOnlyCollection<DayOfWeek>? weekdays)
    {
        return weekdays is not { Count: > 0 }
            || weekdays.Contains(BroadcastTime.ToGermanTime(item.Timestamp).DayOfWeek);
    }

    /// <summary>
    /// Appends the subscription's file name suffix to a title, unless the title already ends with it.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="suffix">The configured suffix, e.g. " - Die Trödel-Show mit Horst Lichter".</param>
    /// <returns>The title with the suffix.</returns>
    internal static string AppendFileNameSuffix(string title, string? suffix)
    {
        var trimmed = suffix?.TrimEnd();
        if (string.IsNullOrWhiteSpace(trimmed) || title.TrimEnd().EndsWith(trimmed.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return title;
        }

        // "- Die Trödel-Show" typed without the leading space would stick to the title.
        return char.IsWhiteSpace(trimmed[0]) ? title + trimmed : title + " " + trimmed;
    }

    /// <summary>
    /// Describes a version the way the subscription wants it: its name for the series, its rules for the title
    /// and the language.
    /// </summary>
    private static VideoInfo? Describe(EnrichedGroup group, ResultItemDto entry, Subscription subscription)
    {
        var videoInfo = group.ToVideoInfo(entry);
        if (videoInfo is null)
        {
            return null;
        }

        var metadata = subscription.Metadata;
        videoInfo.Topic = subscription.Name;
        if (metadata.KeepOriginalTitle)
        {
            videoInfo.Title = entry.Title;
        }

        if (videoInfo.Language == "und" && !string.IsNullOrWhiteSpace(metadata.OriginalLanguage))
        {
            // "en" is accepted, too, but the plugin writes and compares "eng".
            videoInfo.Language = AudioLanguageList.Normalize(metadata.OriginalLanguage);
        }

        if (metadata.AppendDateToTitle || metadata.AppendTimeToTitle)
        {
            videoInfo.Title = AppendAirTime(videoInfo.Title, entry.Timestamp, metadata);

            // A date makes "Tagesschau" an episode, but not a trailer or an interview. An interview with
            // an episode number already is one.
            videoInfo.IsShow |= videoInfo is { IsTrailer: false, IsInterview: false };
        }

        return videoInfo;
    }

    private static string AppendAirTime(string title, DateTimeOffset timestamp, MetadataSettings metadata)
    {
        // MediathekView's timestamps are UTC: the viewer knows the programme by its German
        // time (20:15, not 18-15 in summer), and just after midnight by its German date.
        var airTime = BroadcastTime.ToGermanTime(timestamp);
        var parts = new List<string>();
        if (metadata.AppendDateToTitle)
        {
            parts.Add(airTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (metadata.AppendTimeToTitle)
        {
            // using HH-mm because : is invalid in filenames
            parts.Add(airTime.ToString("HH-mm", CultureInfo.InvariantCulture));
        }

        parts.RemoveAll(part => title.Contains(part, StringComparison.OrdinalIgnoreCase));
        return parts.Count == 0 ? title : $"{title} - {string.Join(' ', parts)}";
    }

    private static (SkipReason Reason, string Text)? FindSkipReason(VideoInfo videoInfo, ResultItemDto entry, Subscription subscription)
    {
        if (!IsOnSelectedWeekday(entry, subscription.Search.BroadcastWeekdays))
        {
            return (SkipReason.Weekday, "it was not broadcast on one of the selected weekdays");
        }

        var accessibility = subscription.Accessibility;
        if (videoInfo.HasAudiodescription && !accessibility.AllowAudioDescription)
        {
            return (SkipReason.AudioDescription, "it has an audio description");
        }

        if (videoInfo.HasSignLanguage && !accessibility.AllowSignLanguage)
        {
            return (SkipReason.SignLanguage, "it has sign language");
        }

        if (videoInfo.HasClearLanguage && !accessibility.AllowClearLanguage)
        {
            return (SkipReason.ClearLanguage, "it has plain language (klare Sprache)");
        }

        if (!AudioLanguageList.Allows(subscription.Download.SelectedAudioLanguages, videoInfo.Language))
        {
            return (SkipReason.Language, $"its language '{videoInfo.Language}' is not one the subscription keeps");
        }

        var series = subscription.Series;
        if (!series.TreatNonEpisodesAsExtras)
        {
            return series.EnforceSeriesParsing && !videoInfo.IsShow
                ? (SkipReason.NoEpisode, "it is no episode")
                : null;
        }

        if (videoInfo.IsTrailer && !series.SaveTrailers)
        {
            return (SkipReason.Trailer, "it is a trailer");
        }

        // "Das Interview (S01/E05)" is an episode by that name. Any other number belongs to something
        // else: "Interview zu Folge 448", "Interview mit Fred Zinnemann (1961)".
        if (videoInfo is { IsInterview: true, HasSeasonEpisodeNumbering: false } && !series.SaveInterviews)
        {
            return (SkipReason.Interview, "it is an interview");
        }

        return videoInfo is { IsTrailer: false, IsInterview: false, IsShow: false } && !series.SaveGenericExtras
            ? (SkipReason.Extra, "it is an extra")
            : null;
    }

    private static PlanKind GetKind(VideoInfo videoInfo, SeriesSettings series)
    {
        return videoInfo switch
        {
            { IsShow: true } => PlanKind.Episode,
            _ when !series.TreatNonEpisodesAsExtras => PlanKind.Movie,
            { IsTrailer: true } => PlanKind.Trailer,
            { IsInterview: true } => PlanKind.Interview,
            _ => PlanKind.Extra,
        };
    }

    private static string? GetFileNumber(VideoInfo videoInfo, MetadataSettings metadata)
    {
        // The original title already has the number, if any.
        if (metadata.KeepOriginalTitle || !videoInfo.IsShow)
        {
            return null;
        }

        if (videoInfo is { SeasonNumber: { } season, EpisodeNumber: { } episode })
        {
            var digits = metadata.ThreeDigitEpisodeNumbers ? "D3" : "D2";
            return $"S{season.ToString("D2", CultureInfo.InvariantCulture)}E{episode.ToString(digits, CultureInfo.InvariantCulture)}";
        }

        return videoInfo.AbsoluteEpisodeNumber?.ToString("D3", CultureInfo.InvariantCulture);
    }

    private static string? GetNfoTitle(VideoInfo videoInfo, MetadataSettings metadata)
    {
        if (!metadata.CreateNfo)
        {
            return null;
        }

        // "Aus dem Titel entfernen" applies to the NFO title only - the episode title
        // Jellyfin shows. The file name keeps the title as the broadcaster sent it.
        return metadata.KeepOriginalTitle ? videoInfo.Title : TitleCleanup.RemoveParts(videoInfo.Title, metadata.TitleRemovals);
    }

    private static int? GetSeasonFolder(VideoInfo videoInfo, Subscription subscription)
    {
        // Extras go into the folder of their season, too, if they name one.
        var belongsToSeason = videoInfo is { IsShow: true, HasSeasonEpisodeNumbering: true } || subscription.Series.TreatNonEpisodesAsExtras;
        return belongsToSeason && !subscription.Metadata.KeepOriginalTitle ? videoInfo.SeasonNumber : null;
    }

    private static FileType GetFileType(VideoInfo videoInfo, Subscription subscription)
    {
        var download = subscription.Download;
        var isExtra = subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow;
        if (download.UseStreamingUrlFiles || (isExtra && subscription.Series.SaveExtrasAsStrm))
        {
            return FileType.Strm;
        }

        // The video comes from the main version, all others only add their sound track. Sign language is part of the picture.
        // Plain language, like audio description, is a second soundtrack for the same picture.
        var isMainVersion = videoInfo is { Language: "deu", HasAudiodescription: false, HasClearLanguage: false };
        return isMainVersion || videoInfo.HasSignLanguage || download.DownloadFullVideoForSecondaryAudio ? FileType.Video : FileType.Audio;
    }
}
