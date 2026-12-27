using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Broadcasters.Api;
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
    private const string German = "deu";

    /// <summary>
    /// Plans all versions of an episode or film.
    /// </summary>
    /// <param name="group">The group with everything that is known about it.</param>
    /// <param name="subscription">The subscription.</param>
    /// <param name="hasGermanElsewhere">Tells whether another group of the search has it in German, null if there is none.</param>
    /// <returns>The plan.</returns>
    public static GroupPlan Plan(EnrichedGroup group, Subscription subscription, Predicate<EnrichedGroup>? hasGermanElsewhere = null)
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
            else if (FindSkipReason(videoInfo, group, entry, subscription) is { } skip)
            {
                skipped.Add(new SkippedVersion(entry, skip.Reason, skip.Text) { Language = videoInfo.Language });
            }
            else
            {
                planned.Add(new PlannedVersion(entry, CreatePlan(videoInfo, PlanSettings.Of(subscription))) { Group = group.Key });
            }
        }

        // Without German, there would be no picture at all. Most originals only stand next to a German version, in an entry of their own.
        if (group.ArteProgramme is not null || !(HasGerman(group) || hasGermanElsewhere?.Invoke(group) == true))
        {
            AddPictures(planned, subscription);
        }

        return new GroupPlan(group.Key, planned, skipped);
    }

    /// <summary>
    /// Finds out which episodes and films of a search are there in German. MediathekView has an entry for every version and does not
    /// say which ones belong together, but they have the same title or number.
    /// </summary>
    /// <param name="groups">All groups of the search.</param>
    /// <returns>Tells whether an episode or film is there in German.</returns>
    public static Predicate<EnrichedGroup> FindGerman(IEnumerable<EnrichedGroup> groups)
    {
        var german = groups.Where(HasGerman).SelectMany(GetNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return group => GetNames(group).Any(german.Contains);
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

        return CreatePlan(videoInfo, PlanSettings.Default(videoInfo.Topic)) with { FileType = FileType.Video };
    }

    /// <summary>
    /// Plans how a video is saved, without asking whether the subscription wants it.
    /// </summary>
    /// <param name="videoInfo">The video, described the way the subscription wants it.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The plan.</returns>
    internal static DownloadPlan CreatePlan(VideoInfo videoInfo, PlanSettings settings)
    {
        var metadata = settings.Metadata;
        var shownTitle = GetShownTitle(videoInfo, metadata);
        return new DownloadPlan
        {
            Kind = GetKind(videoInfo, settings.Series),
            SeriesName = settings.SeriesName,
            Title = videoInfo.Title,
            ShownTitle = shownTitle,
            FileTitle = AppendFileNameSuffix(videoInfo.Title, metadata.FileNameSuffix),
            FileNumber = GetFileNumber(videoInfo, metadata),
            NfoTitle = metadata.CreateNfo ? shownTitle : null,
            SeasonNumber = videoInfo.SeasonNumber,
            EpisodeNumber = videoInfo.EpisodeNumber,
            AbsoluteEpisodeNumber = videoInfo.AbsoluteEpisodeNumber,
            PartNumber = videoInfo.PartNumber,
            SeasonFolder = GetSeasonFolder(videoInfo, settings),
            Language = videoInfo.Language,
            IsMainVideo = videoInfo.Language == German,
            IsOriginal = videoInfo.IsOriginal,
            SubtitleLanguage = videoInfo.SubtitleLanguage,
            HasAudiodescription = videoInfo.HasAudiodescription,
            HasSignLanguage = videoInfo.HasSignLanguage,
            HasClearLanguage = videoInfo.HasClearLanguage,
            IsTrailer = videoInfo.IsTrailer,
            IsInterview = videoInfo.IsInterview,
            SubtitleType = videoInfo.SubtitleType,
            FileType = GetFileType(videoInfo, settings),
            DownloadDirectory = string.IsNullOrWhiteSpace(settings.Download.DownloadPath) ? null : settings.Download.DownloadPath,
            AlwaysCreateSubfolder = settings.Download.AlwaysCreateSubfolder,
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
            videoInfo.Title = group.GetNamingEntry(entry).Title;
        }

        if (videoInfo.Language == "und" && !string.IsNullOrWhiteSpace(metadata.OriginalLanguage))
        {
            // "en" is accepted, too, but the plugin writes and compares "eng".
            videoInfo.Language = LanguageCode.Normalize(metadata.OriginalLanguage);
        }

        if (metadata.AppendDateToTitle || metadata.AppendTimeToTitle)
        {
            videoInfo.Title = AppendAirTime(videoInfo.Title, group.GetNamingEntry(entry).Timestamp, metadata);

            // A date makes "Tagesschau" an episode, but not a trailer or an interview. An interview with
            // an episode number already is one.
            videoInfo.IsShow |= videoInfo is { IsTrailer: false, IsInterview: false };
        }

        return videoInfo;
    }

    private static bool HasGerman(EnrichedGroup group) => group.Versions.Any(version =>
        group.ToVideoInfo(version.Entry) is { Language: German, HasAudiodescription: false, HasClearLanguage: false, HasSignLanguage: false });

    private static IEnumerable<string> GetNames(EnrichedGroup group)
    {
        var episode = group.Episode;
        if (episode.Title?.Value is { Length: > 0 } title)
        {
            yield return $"{episode.PartNumber?.Value} {title}";
        }

        if (episode is { SeasonNumber.Value: { } season, EpisodeNumber.Value: { } number })
        {
            yield return $"S{season}E{number}";
        }
    }

    /// <summary>
    /// Decides which versions of a programme without a German version are saved with their picture, and which ones of arte.
    /// </summary>
    /// <remarks>
    /// Many programmes are only shown in the original, in French or in another language, and never get a German version. And
    /// some languages have a cut of their own: next to the picture of another one their sound would be out of sync.
    /// </remarks>
    private static void AddPictures(List<PlannedVersion> planned, Subscription subscription)
    {
        // With all pictures or none, there is nothing to decide.
        if (planned.Exists(version => version.Plan.FileType == FileType.Strm) || subscription.Download.DownloadFullVideoForSecondaryAudio)
        {
            return;
        }

        // The German version, unless it is only there because it is the original ("fra, und"). With sign language, the picture
        // is another one.
        var candidates = planned.Where(version => version.Plan is { HasAudiodescription: false, HasClearLanguage: false, HasSignLanguage: false }).ToList();
        var wantsGerman = AudioLanguageList.Allows(subscription.Download.SelectedAudioLanguages, German);
        var main = candidates.Find(version => wantsGerman && version.Plan.Language == German) ?? candidates.MinBy(version => VersionPreference.Rate(version, subscription.Download));
        for (var i = 0; main is not null && i < planned.Count; i++)
        {
            var version = planned[i];
            if (version.Plan.HasSignLanguage)
            {
                continue;
            }

            var isMain = version.Plan.Language == main.Plan.Language && candidates.Contains(version);
            var hasPicture = isMain || CutLength.IsSame(version.Entry.Duration, main.Entry.Duration) == false;
            planned[i] = version with { Plan = version.Plan with { FileType = hasPicture ? FileType.Video : FileType.Audio, IsMainVideo = isMain } };
        }
    }

    private static string AppendAirTime(string title, DateTimeOffset timestamp, MetadataSettings metadata)
    {
        // MediathekView's timestamps are UTC: the viewer knows the programme by its German
        // time (20:15, not 18-15 in summer), and just after midnight by its German date.
        var airTime = BroadcastTime.ToGermanTime(timestamp);
        var parts = new List<string>();
        if (metadata.AppendDateToTitle)
        {
            parts.Add(BroadcastTime.ToGermanDate(timestamp));
        }

        if (metadata.AppendTimeToTitle)
        {
            // using HH-mm because : is invalid in filenames
            parts.Add(airTime.ToString("HH-mm", CultureInfo.InvariantCulture));
        }

        parts.RemoveAll(part => title.Contains(part, StringComparison.OrdinalIgnoreCase));
        return parts.Count == 0 ? title : $"{title} - {string.Join(' ', parts)}";
    }

    private static (SkipReason Reason, string Text)? FindSkipReason(VideoInfo videoInfo, EnrichedGroup group, ResultItemDto entry, Subscription subscription)
    {
        if (!IsOnSelectedWeekday(group.GetNamingEntry(entry), subscription.Search.BroadcastWeekdays))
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

        // "und" in the list means the original, whatever its language is. For arte it is often known.
        // If a broadcaster did not answer, it can be any: a download waits with it, but the channel and the test show it.
        var languages = subscription.Download.SelectedAudioLanguages;
        var isUnanswered = group.Versions.First(version => ReferenceEquals(version.Entry, entry)).Facts.CanBeAskedAgain?.Value == true;
        if (!isUnanswered && !AudioLanguageList.Allows(languages, videoInfo.Language) && !(videoInfo.IsOriginal == true && AudioLanguageList.Allows(languages, "und")))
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

        return videoInfo is { IsTrailer: false, IsInterview: false, IsShow: false, IsMovie: false } && !series.SaveGenericExtras
            ? (SkipReason.Extra, "it is an extra")
            : null;
    }

    private static PlanKind GetKind(VideoInfo videoInfo, SeriesSettings series)
    {
        return videoInfo switch
        {
            { IsShow: true } => PlanKind.Episode,
            _ when videoInfo.IsMovie || !series.TreatNonEpisodesAsExtras => PlanKind.Movie,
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

    private static string GetShownTitle(VideoInfo videoInfo, MetadataSettings metadata)
    {
        // "Aus dem Titel entfernen" only applies to the title Jellyfin shows, in the NFO file and in the
        // metadata of the video. The file name keeps the title as the broadcaster sent it.
        return metadata.KeepOriginalTitle ? videoInfo.Title : TitleCleanup.RemoveParts(videoInfo.Title, metadata.TitleRemovals);
    }

    private static int? GetSeasonFolder(VideoInfo videoInfo, PlanSettings settings)
    {
        // Extras go into the folder of their season, too, if they name one.
        var belongsToSeason = videoInfo is { IsShow: true, HasSeasonEpisodeNumbering: true } || (settings.Series.TreatNonEpisodesAsExtras && !videoInfo.IsMovie);
        return belongsToSeason && !settings.Metadata.KeepOriginalTitle ? videoInfo.SeasonNumber : null;
    }

    private static FileType GetFileType(VideoInfo videoInfo, PlanSettings settings)
    {
        var download = settings.Download;
        var isExtra = settings.Series.TreatNonEpisodesAsExtras && videoInfo is { IsShow: false, IsMovie: false };
        if (download.UseStreamingUrlFiles || (isExtra && settings.Series.SaveExtrasAsStrm))
        {
            return FileType.Strm;
        }

        // The video comes from the main version, all others only add their sound track. Sign language is part of the picture.
        // Plain language, like audio description, is a second soundtrack for the same picture.
        var isMainVersion = videoInfo is { Language: German, HasAudiodescription: false, HasClearLanguage: false };
        return isMainVersion || videoInfo.HasSignLanguage || download.DownloadFullVideoForSecondaryAudio ? FileType.Video : FileType.Audio;
    }
}
