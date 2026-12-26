using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// How one version is saved. All settings of the subscription are already applied: file names, NFO files and
/// embedded metadata only read the plan.
/// </summary>
public sealed record DownloadPlan
{
    /// <summary>
    /// Gets what the video is saved as.
    /// </summary>
    public required PlanKind Kind { get; init; }

    /// <summary>
    /// Gets the name of the series, used for its folder.
    /// </summary>
    public required string SeriesName { get; init; }

    /// <summary>
    /// Gets the title to show.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// Gets the title Jellyfin shows: without the text the user wants removed.
    /// </summary>
    public required string ShownTitle { get; init; }

    /// <summary>
    /// Gets the title in the file name, which can end with a suffix.
    /// </summary>
    public required string FileTitle { get; init; }

    /// <summary>
    /// Gets the number in front of the title in the file name ("S01E05", "005"), or null for none.
    /// </summary>
    public string? FileNumber { get; init; }

    /// <summary>
    /// Gets the title in the NFO file, or null if none is written.
    /// </summary>
    public string? NfoTitle { get; init; }

    /// <summary>
    /// Gets the season number.
    /// </summary>
    public int? SeasonNumber { get; init; }

    /// <summary>
    /// Gets the episode number within the season.
    /// </summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>
    /// Gets the episode number counted through all seasons.
    /// </summary>
    public int? AbsoluteEpisodeNumber { get; init; }

    /// <summary>
    /// Gets the part, if the broadcaster shows the episode as several videos.
    /// </summary>
    public int? PartNumber { get; init; }

    /// <summary>
    /// Gets the season whose folder the video belongs into, or null for none.
    /// </summary>
    public int? SeasonFolder { get; init; }

    /// <summary>
    /// Gets the 3-letter ISO code of the language.
    /// </summary>
    public required string Language { get; init; }

    /// <summary>
    /// Gets a value indicating whether it is the original version, not a dubbed one. Null if that is unknown.
    /// </summary>
    public bool? IsOriginal { get; init; }

    /// <summary>
    /// Gets a value indicating whether a video of this version is the one all others go by. It has no language in its name:
    /// Jellyfin only finds soundtracks and subtitles whose name begins with that of the video.
    /// </summary>
    public bool IsMainVideo { get; init; }

    /// <summary>
    /// Gets the path of the main video if everything was saved under another name before, for example because only the French page
    /// of arte was listed then. Null if all files are named after this plan.
    /// </summary>
    public string? KnownVideoPath { get; init; }

    /// <summary>
    /// Gets a value indicating whether Jellyfin shall play this soundtrack by itself, although the video next to it has another
    /// one. It only looks for that in the name of the file.
    /// </summary>
    public bool IsDefaultTrack { get; init; }

    /// <summary>
    /// Gets the 3-letter ISO code of the language of the subtitles, or null if it is unknown.
    /// </summary>
    public string? SubtitleLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has an audio description.
    /// </summary>
    public bool HasAudiodescription { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has sign language.
    /// </summary>
    public bool HasSignLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether the version has clear language.
    /// </summary>
    public bool HasClearLanguage { get; init; }

    /// <summary>
    /// Gets a value indicating whether it is a trailer, whatever it is saved as.
    /// </summary>
    public bool IsTrailer { get; init; }

    /// <summary>
    /// Gets a value indicating whether it is an interview, whatever it is saved as.
    /// </summary>
    public bool IsInterview { get; init; }

    /// <summary>
    /// Gets the format of the subtitle that is downloaded along with the video, if known.
    /// </summary>
    public SubtitleType? SubtitleType { get; init; }

    /// <summary>
    /// Gets the type of the main file: the whole video, only its sound or a link to it.
    /// </summary>
    public required FileType FileType { get; init; }

    /// <summary>
    /// Gets the folder chosen for the subscription, or null to use the default folder.
    /// </summary>
    public string? DownloadDirectory { get; init; }

    /// <summary>
    /// Gets a value indicating whether films get a folder named after the series, too.
    /// </summary>
    public bool AlwaysCreateSubfolder { get; init; }

    /// <summary>
    /// Plans the video all versions go by, whatever this one is.
    /// </summary>
    /// <returns>The plan.</returns>
    public DownloadPlan ToMainVideo() => this with { FileType = FileType.Video, IsMainVideo = true, HasAudiodescription = false, HasSignLanguage = false, HasClearLanguage = false };

    /// <summary>
    /// Adds a text to the title, wherever it is used. In the file name alone it would not be enough: Jellyfin would show both
    /// videos with the same title, or take them for two versions of one film.
    /// </summary>
    /// <param name="addition">The text, " - 2026-12-08".</param>
    /// <returns>The plan.</returns>
    public DownloadPlan AddToTitle(string addition) => this with
    {
        Title = Title + addition,
        ShownTitle = ShownTitle + addition,
        NfoTitle = NfoTitle is null ? null : NfoTitle + addition,

        // The suffix all file names of the subscription end with comes last.
        FileTitle = FileTitle.StartsWith(Title, StringComparison.Ordinal) ? Title + addition + FileTitle[Title.Length..] : FileTitle + addition,
    };

    /// <summary>
    /// Creates the video info the duplicate detection and the download still work with (#241).
    /// </summary>
    /// <returns>The video info.</returns>
    public VideoInfo ToVideoInfo() => new()
    {
        Topic = SeriesName,
        Title = Title,
        SeasonNumber = SeasonNumber,
        EpisodeNumber = EpisodeNumber,
        AbsoluteEpisodeNumber = AbsoluteEpisodeNumber,
        PartNumber = PartNumber,
        IsShow = Kind == PlanKind.Episode,
        IsTrailer = IsTrailer,
        IsInterview = IsInterview,
        Language = Language,
        IsOriginal = IsOriginal,
        SubtitleLanguage = SubtitleLanguage,
        HasAudiodescription = HasAudiodescription,
        HasSignLanguage = HasSignLanguage,
        HasClearLanguage = HasClearLanguage,
        SubtitleType = SubtitleType,
    };
}
