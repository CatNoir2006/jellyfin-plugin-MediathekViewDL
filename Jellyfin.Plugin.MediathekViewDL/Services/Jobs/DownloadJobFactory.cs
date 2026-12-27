using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <inheritdoc />
public class DownloadJobFactory : IDownloadJobFactory
{
    private const string German = "deu";

    private readonly IFileNameBuilderService _fileNameBuilder;
    private readonly IVideoQualitySelector _qualitySelector;
    private readonly IEmbeddedMetadataReader _metadataReader;
    private readonly IDownloadQueueManager _queue;
    private readonly ISameTitleResolver _sameTitleResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadJobFactory"/> class.
    /// </summary>
    /// <param name="fileNameBuilder">The file name builder service.</param>
    /// <param name="qualitySelector">The video quality selector.</param>
    /// <param name="metadataReader">Reads the language of a video that is already there.</param>
    /// <param name="queue">Knows which videos are still loading.</param>
    /// <param name="sameTitleResolver">Keeps programmes with the same title apart.</param>
    public DownloadJobFactory(
        IFileNameBuilderService fileNameBuilder,
        IVideoQualitySelector qualitySelector,
        IEmbeddedMetadataReader metadataReader,
        IDownloadQueueManager queue,
        ISameTitleResolver sameTitleResolver)
    {
        _fileNameBuilder = fileNameBuilder;
        _qualitySelector = qualitySelector;
        _metadataReader = metadataReader;
        _queue = queue;
        _sameTitleResolver = sameTitleResolver;
    }

    /// <inheritdoc />
    public async Task<PlannedVersion?> PlaceAsync(PlannedVersion version, JobSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(settings);

        // Next to a video that is not German, arte's versions depend on it. The others only do so without a German one, as the main
        // video themselves.
        var (entry, plan) = version;
        var isNormal = plan is { HasAudiodescription: false, HasClearLanguage: false };
        if (settings.Paths is not null
            || plan is { FileType: FileType.Strm } or { HasSignLanguage: true }
            || (!(isNormal && plan.IsMainVideo) && ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) is null)
            || GetPaths(plan.ToMainVideo(), settings) is not { MainFilePath: var mainVideo })
        {
            return version;
        }

        // In this order: once it is no longer pending, the file is there. Another entry of the very same video need not wait: if
        // the first one is broken, it would do so in every run.
        if (_queue.IsPending(mainVideo))
        {
            return isNormal && plan.IsMainVideo && _queue.FindPending(mainVideo) is { } first && first.ItemInfo.Language == plan.Language
                && !(Programme.Of(first.MediaMetadata) is { } pending && Programme.Of(version)?.IsOther(pending) == true) ? version : null;
        }

        if (!File.Exists(mainVideo))
        {
            return version;
        }

        var (existing, isUnreadable) = await _metadataReader.TryReadAsync(mainVideo, cancellationToken).ConfigureAwait(false);

        // If it is another programme, it came after the title was chosen. The next run gives this one another title.
        if (isUnreadable || (Programme.Of(existing) is { } programme && Programme.Of(version)?.IsOther(programme) == true))
        {
            return null;
        }

        // A file without a note is from elsewhere or an earlier version of the plugin, and counts as German.
        if (isNormal && (existing?.HasLanguageOf(version) ?? (plan.Language == German || existing?.Language is { Length: > 0 })))
        {
            return version with { Plan = plan with { FileType = FileType.Video, IsMainVideo = true } };
        }

        // Only the soundtrack is missing. If the length differs, the sound would not fit: then the whole video gets its language
        // into the name instead of counting as downloaded.
        var wholeVideo = plan with { FileType = FileType.Video, IsMainVideo = false };
        var wantsSound = settings is { Context: DownloadContext.Subscription, Quality.DownloadFullVideoForSecondaryAudio: false };
        var fits = wantsSound && (CutLength.IsSame(TimeSpan.FromSeconds(existing?.DurationSeconds ?? 0), entry.Duration) ?? plan.FileType == FileType.Audio);

        // German would have been the main video, so it shall also play by itself now. If it only comes along as the original, it is
        // no main video in the plan.
        var sound = plan with { FileType = FileType.Audio, IsMainVideo = false, IsDefaultTrack = plan.IsDefaultTrack || (plan.IsMainVideo && plan.Language == German) };
        if (fits)
        {
            return version with { Plan = File.Exists(GetPaths(wholeVideo, settings)!.MainFilePath) ? wholeVideo : sound };
        }

        // arte can name another length once the German page is there. That is no reason to load a language again whose sound is there.
        if (wantsSound && GetPaths(sound, settings)!.MainFilePath is var soundtrack && File.Exists(soundtrack))
        {
            (existing, isUnreadable) = await _metadataReader.TryReadAsync(soundtrack, cancellationToken).ConfigureAwait(false);
            if (isUnreadable)
            {
                return null;
            }

            if (Programme.Of(existing) is { } there && there.Number == Programme.Of(version)?.Number)
            {
                return version with { Plan = sound };
            }
        }

        return version with { Plan = wholeVideo };
    }

    /// <inheritdoc />
    public async Task<JobResult> CreateAsync(PlannedVersion version, JobSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(settings);

        // The subscription does it for all versions at once.
        if (settings is { Context: DownloadContext.Manual, Paths: null })
        {
            var named = await _sameTitleResolver.ResolveAsync([version], settings.Context, new Dictionary<string, Programme>(), cancellationToken).ConfigureAwait(false);
            if (named is null)
            {
                return new JobResult(null, JobFailure.VideoNotReady, "a file with its name is still loading or cannot be read now");
            }

            version = named[0];
        }

        // Before the address: finding that one can mean to probe every stream.
        if (await PlaceAsync(version, settings, cancellationToken).ConfigureAwait(false) is not { } placed)
        {
            return new JobResult(null, JobFailure.VideoNotReady, "its video is still loading or cannot be read now");
        }

        var (entry, plan) = placed;
        var paths = GetPaths(plan, settings);
        if (paths is null)
        {
            return new JobResult(null, JobFailure.NoPath, "no folder is configured for it");
        }

        var videoUrl = await _qualitySelector.SelectBestUrlAsync(entry, settings.Quality, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(videoUrl))
        {
            return new JobResult(null, JobFailure.NoVideoUrl, "no video address matches the quality settings");
        }

        var job = new DownloadJob
        {
            ItemId = entry.Id,
            Group = version.Group,

            // Also the one whose ID the job has, if its address is another one: the IDs of MediathekView change.
            ReplacedItems = version.Replaced.Select(replaced => (replaced.Id, VideoUrl: replaced.GetAddress())).Where(replaced => replaced != (entry.Id, videoUrl)).Distinct().ToList(),

            // By hand, the user picked this very entry.
            Title = settings.Context == DownloadContext.Manual ? entry.Title : plan.Title,
            ItemInfo = plan.ToVideoInfo(),

            // The subtitle is noted even if it is not downloaded, so that the subtitle provider can offer it later.
            MediaMetadata = MediaMetadataFactory.Create(entry, videoUrl, GetGermanSubtitle(entry)?.Url, plan),
            NfoMetadata = CreateNfo(entry, plan, paths.NfoFilePath),
        };

        job.DownloadItems.Add(new DownloadItem { SourceUrl = videoUrl, DestinationPath = paths.MainFilePath, JobType = GetJobType(plan.FileType), Quality = settings.Quality });
        foreach (var subtitle in GetSubtitles(entry, settings))
        {
            // Formats next to each other only differ in the extension.
            var path = subtitle.Language is not null ? _fileNameBuilder.GetSubtitlePath(plan, paths, subtitle)
                : settings.AllSubtitleFormats && subtitle.Type == SubtitleType.WEBVTT ? Path.ChangeExtension(paths.SubtitleFilePath, ".vtt") : paths.SubtitleFilePath;
            job.DownloadItems.Add(new DownloadItem { SourceUrl = subtitle.Url, DestinationPath = path, JobType = DownloadType.SubtitleDownload });
        }

        return new JobResult(job);
    }

    private static DownloadType GetJobType(FileType fileType) => fileType switch
    {
        FileType.Video => DownloadType.FFmpegDownload,
        FileType.Audio => DownloadType.AudioExtraction,
        FileType.Strm => DownloadType.StreamingUrl,
        _ => throw new ArgumentOutOfRangeException(nameof(fileType), fileType, "Not the main file of a download."),
    };

    // The subtitle provider only offers German ones. MediathekView does not name the language, there it is German.
    private static SubtitleUrlDto? GetGermanSubtitle(ResultItemDto entry)
    {
        var subtitle = entry.GetSubtitle();
        return subtitle?.Language is null or "deu" ? subtitle : null;
    }

    private static IEnumerable<SubtitleUrlDto> GetSubtitles(ResultItemDto entry, JobSettings settings)
    {
        if (!settings.DownloadSubtitles)
        {
            return [];
        }

        if (settings.AllSubtitleFormats)
        {
            return entry.SubtitleUrls.Where(subtitle => subtitle.Type != SubtitleType.Unknown);
        }

        return entry.GetSubtitle() is { } best && !string.IsNullOrWhiteSpace(best.Url) ? [best] : [];
    }

    private static NfoDTO? CreateNfo(ResultItemDto entry, DownloadPlan plan, string path)
    {
        if (plan.NfoTitle is null)
        {
            return null;
        }

        var seriesName = string.IsNullOrWhiteSpace(plan.SeriesName) ? entry.Topic : plan.SeriesName;
        return new NfoDTO
        {
            Title = plan.NfoTitle,
            Description = entry.Description,
            Show = plan.SeasonNumber.HasValue ? seriesName : string.Empty,
            Season = plan.SeasonNumber,
            Episode = plan.EpisodeNumber,
            Id = entry.Id,
            FilePath = path,
            Studio = entry.Channel,
            RunTime = entry.Duration,
            AirDate = entry.Timestamp.DateTime,
            Set = string.Empty,
        };
    }

    private DownloadPaths? GetPaths(DownloadPlan plan, JobSettings settings)
    {
        if (settings.Paths is not { } custom)
        {
            var paths = _fileNameBuilder.GenerateDownloadPaths(plan, settings.Context);
            return paths.IsValid ? paths : null;
        }

        // Only the name of the subtitle is left to find. No default folder is needed for that.
        var usual = _fileNameBuilder.GenerateDownloadPaths(plan with { DownloadDirectory = custom.Directory }, settings.Context);
        var subtitleName = string.IsNullOrWhiteSpace(custom.SubtitleName) ? Path.GetFileName(usual.SubtitleFilePath) : _fileNameBuilder.SanitizeFileName(custom.SubtitleName);
        var mainFile = Path.Combine(custom.Directory, _fileNameBuilder.SanitizeFileName(custom.FileName));
        return new DownloadPaths
        {
            DirectoryPath = custom.Directory,
            MainType = usual.MainType,
            MainFilePath = mainFile,
            SubtitleFilePath = Path.Combine(custom.Directory, subtitleName),
            NfoFilePath = Path.ChangeExtension(mainFile, ".nfo"),
        };
    }
}
