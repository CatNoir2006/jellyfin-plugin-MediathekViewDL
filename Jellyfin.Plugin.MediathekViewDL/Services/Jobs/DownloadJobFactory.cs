using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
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
    private readonly IFileNameBuilderService _fileNameBuilder;
    private readonly IVideoQualitySelector _qualitySelector;
    private readonly IEmbeddedMetadataReader _metadataReader;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadJobFactory"/> class.
    /// </summary>
    /// <param name="fileNameBuilder">The file name builder service.</param>
    /// <param name="qualitySelector">The video quality selector.</param>
    /// <param name="metadataReader">Reads the language of a video that is already there.</param>
    public DownloadJobFactory(IFileNameBuilderService fileNameBuilder, IVideoQualitySelector qualitySelector, IEmbeddedMetadataReader metadataReader)
    {
        _fileNameBuilder = fileNameBuilder;
        _qualitySelector = qualitySelector;
        _metadataReader = metadataReader;
    }

    /// <inheritdoc />
    public async Task<JobResult> CreateAsync(PlannedVersion version, JobSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(settings);

        // Before the address: finding that one can mean to probe every stream.
        var (entry, plan) = version;
        var paths = GetPaths(plan, settings);
        if (paths is null)
        {
            return new JobResult(null, JobFailure.NoPath, "no folder is configured for it");
        }

        if (settings.Paths is null
            && plan is { FileType: FileType.Video, IsMainVideo: true }
            && await _metadataReader.HasOtherLanguageAsync(paths.MainFilePath, version, cancellationToken).ConfigureAwait(false))
        {
            // Another language has the name. This one gets its language into the name instead of counting as downloaded.
            plan = plan with { IsMainVideo = false };
            paths = GetPaths(plan, settings)!;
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

        job.DownloadItems.Add(new DownloadItem { SourceUrl = videoUrl, DestinationPath = paths.MainFilePath, JobType = GetJobType(plan.FileType) });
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
