using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Api.Models.Enums;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediaBrowser.Common.Api;
using MediathekView.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Controller;

/// <summary>
/// The controller for managing downloads.
/// </summary>
[ApiController]
[Route("MediathekViewDL/[controller]")]
[Authorize(Policy = Policies.RequiresElevation)]
public class DownloadsController : ControllerBase
{
    private readonly IDownloadQueueManager _downloadQueueManager;
    private readonly IDownloadHistoryRepository _downloadHistoryRepository;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IEnrichmentService _enrichmentService;
    private readonly IFileNameBuilderService _fileNameBuilder;
    private readonly IDownloadJobFactory _jobFactory;
    private readonly ILogger<DownloadsController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadsController"/> class.
    /// </summary>
    /// <param name="downloadQueueManager">The download queue manager.</param>
    /// <param name="downloadHistoryRepository">The download history repository.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="enrichmentService">The enrichment service.</param>
    /// <param name="fileNameBuilder">The file name builder service.</param>
    /// <param name="jobFactory">The job factory.</param>
    /// <param name="logger">The logger.</param>
    public DownloadsController(
        IDownloadQueueManager downloadQueueManager,
        IDownloadHistoryRepository downloadHistoryRepository,
        IConfigurationProvider configurationProvider,
        IEnrichmentService enrichmentService,
        IFileNameBuilderService fileNameBuilder,
        IDownloadJobFactory jobFactory,
        ILogger<DownloadsController> logger)
    {
        _downloadQueueManager = downloadQueueManager;
        _downloadHistoryRepository = downloadHistoryRepository;
        _configurationProvider = configurationProvider;
        _enrichmentService = enrichmentService;
        _fileNameBuilder = fileNameBuilder;
        _jobFactory = jobFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets the currently active downloads.
    /// </summary>
    /// <returns>A list of active downloads.</returns>
    [HttpGet("Active")]
    public ActionResult<IEnumerable<ActiveDownload>> GetActiveDownloads()
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            return StatusCode(503, new ApiErrorDto(ApiErrorId.InitializationError, Plugin.Instance.InitializationException.Message));
        }

        return Ok(_downloadQueueManager.GetActiveDownloads());
    }

    /// <summary>
    /// Gets the files in the download history.
    /// </summary>
    /// <param name="limit">The maximum number of files to return.</param>
    /// <returns>The files, newest first.</returns>
    [HttpGet("History")]
    public async Task<ActionResult<IEnumerable<DownloadHistoryEntryDto>>> GetDownloadHistory([FromQuery] int limit = 50)
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            return StatusCode(503, new ApiErrorDto(ApiErrorId.InitializationError, Plugin.Instance.InitializationException.Message));
        }

        // The newest files cannot belong to more episodes than there are files.
        var episodes = await _downloadHistoryRepository.GetRecentAsync(limit).ConfigureAwait(false);
        return Ok(SortByAge(episodes.SelectMany(GetFiles)).Take(limit));
    }

    /// <summary>
    /// Gets the download history by episode or film.
    /// </summary>
    /// <param name="limit">The maximum number of episodes and films to return.</param>
    /// <returns>The episodes and films, newest first.</returns>
    [HttpGet("History/Grouped")]
    public async Task<ActionResult<IEnumerable<GroupedDownloadHistoryDto>>> GetGroupedDownloadHistory([FromQuery] int limit = 100)
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            return StatusCode(503, new ApiErrorDto(ApiErrorId.InitializationError, Plugin.Instance.InitializationException.Message));
        }

        var episodes = await _downloadHistoryRepository.GetRecentAsync(limit).ConfigureAwait(false);

        // Two entries can have led to the same file. And there is none if the history was reset just now.
        return Ok(
            from episode in episodes
            let files = SortByAge(GetFiles(episode)).DistinctBy(file => file.DownloadPath).ToList()
            where files.Count > 0
            select new GroupedDownloadHistoryDto
            {
                Id = episode.Id,
                SubscriptionId = episode.SubscriptionId ?? Guid.Empty,
                Title = episode.Title ?? string.Empty,
                DisplayName = string.IsNullOrWhiteSpace(episode.Title)
                    ? Path.GetFileName(files[0].DownloadPath)
                    : EpisodeLabel.AddTo(episode.Title, episode.SeasonNumber, episode.EpisodeNumber, episode.AbsoluteEpisodeNumber, episode.PartNumber, episode.SeriesName),
                ItemId = files[0].ItemId,
                LatestTimestamp = files[0].Timestamp,
                Entries = files,
            });
    }

    private static IEnumerable<DownloadHistoryEntryDto> GetFiles(HistoryEpisode episode) =>
        from version in episode.Versions
        from file in version.Files
        where file.Path is not null
        select new DownloadHistoryEntryDto
        {
            Id = file.Id,
            SubscriptionId = episode.SubscriptionId ?? Guid.Empty,
            VideoUrl = file.Url ?? string.Empty,
            DownloadPath = file.Path!,
            ItemId = version.ItemId ?? string.Empty,
            Title = episode.Title ?? string.Empty,
            Language = version.Language ?? string.Empty,
            Timestamp = file.CreatedAt,
        };

    private static IOrderedEnumerable<DownloadHistoryEntryDto> SortByAge(IEnumerable<DownloadHistoryEntryDto> files) =>
        files.OrderByDescending(file => file.Timestamp).ThenByDescending(file => file.Id);

    /// <summary>
    /// Cancels a specific download.
    /// </summary>
    /// <param name="id">The active download identifier.</param>
    /// <returns>An OK result.</returns>
    [HttpDelete("{id}")]
    public IActionResult CancelDownload([FromRoute] Guid id)
    {
        try
        {
            _downloadQueueManager.CancelJob(id);
            return Ok($"Download '{id}' Abbruch angefordert.");
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new ApiErrorDto(ApiErrorId.NotFound, $"Download mit ID '{id}' wurde nicht gefunden."));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new ApiErrorDto(ApiErrorId.InvalidOperation, ex.Message));
        }
    }

    /// <summary>
    /// Cancels all active downloads.
    /// </summary>
    /// <returns>An OK result.</returns>
    [HttpDelete]
    public IActionResult CancelAllDownloads()
    {
        _downloadQueueManager.CancelAllJobs();
        return Ok("Abbruch aller Downloads angefordert.");
    }

    /// <summary>
    /// Clears all finished, failed or cancelled downloads from the active list.
    /// </summary>
    /// <returns>An OK result.</returns>
    [HttpPost("ClearInactive")]
    public IActionResult ClearInactiveDownloads()
    {
        _downloadQueueManager.ClearInactiveJobs();
        return Ok("Inaktive Downloads aus der Liste entfernt.");
    }

    /// <summary>
    /// Triggers a download for a single item.
    /// </summary>
    /// <param name="item">The item to download.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>An OK result.</returns>
    [HttpPost]
    public async Task<IActionResult> Download([FromBody] ResultItemDto? item, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            return StatusCode(503, new ApiErrorDto(ApiErrorId.InitializationError, Plugin.Instance.InitializationException.Message));
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            _logger.LogError("Plugin configuration is not available. Cannot start manual download.");
            return StatusCode(500, new ApiErrorDto(ApiErrorId.ConfigurationNotAvailable, "Plugin-Konfiguration ist nicht verfügbar."));
        }

        if (item == null)
        {
            return InvalidItem();
        }

        var settings = JobSettings.ForManualDownload(config, config.Download.DownloadSubtitles);
        return await QueueAsync(item, settings, config, cancellationToken).ConfigureAwait(false)
            ?? Ok($"Download für '{item.Title}' in Warteschlange.");
    }

    /// <summary>
    /// Triggers an advanced download for a single item with custom options.
    /// </summary>
    /// <param name="options">The advanced download options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>An OK result.</returns>
    [HttpPost("Advanced")]
    public async Task<IActionResult> AdvancedDownload([FromBody] AdvancedDownloadOptions? options, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.InitializationException is not null)
        {
            return StatusCode(503, new ApiErrorDto(ApiErrorId.InitializationError, Plugin.Instance.InitializationException.Message));
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            _logger.LogError("Plugin configuration is not available. Cannot start advanced download.");
            return StatusCode(500, new ApiErrorDto(ApiErrorId.ConfigurationNotAvailable, "Plugin-Konfiguration ist nicht verfügbar."));
        }

        if (options == null)
        {
            return BadRequest(new ApiErrorDto(ApiErrorId.InvalidOptions, "Erweiterte Download-Optionen sind erforderlich."));
        }

        var item = options.Item;
        if (string.IsNullOrWhiteSpace(options.DownloadPath) || string.IsNullOrWhiteSpace(options.FileName))
        {
            return BadRequest(new ApiErrorDto(ApiErrorId.InvalidOptions, "Download-Pfad und Dateiname sind für den erweiterten Download erforderlich."));
        }

        if (!_fileNameBuilder.IsPathSafe(options.DownloadPath))
        {
            _logger.LogWarning("Blocked advanced download request to unsafe path: {Path}", options.DownloadPath);
            return BadRequest(new ApiErrorDto(ApiErrorId.UnsafePath, "Der angegebene Download-Pfad ist nicht zulässig. Bitte verwenden Sie einen Pfad innerhalb Ihrer Bibliothek oder der konfigurierten Download-Verzeichnisse."));
        }

        if (_fileNameBuilder.SanitizeFileName(options.FileName) != options.FileName)
        {
            return BadRequest(new ApiErrorDto(ApiErrorId.InvalidFilename, "Der Dateiname enthält ungültige Zeichen."));
        }

        _logger.LogInformation("Advanced download to path: {Path} with filename: {FileName}", options.DownloadPath, options.FileName);

        var settings = JobSettings.ForManualDownload(config, options.DownloadSubtitles, new CustomPaths(options.DownloadPath, options.FileName, options.SubtitleName));
        return await QueueAsync(item, settings, config, cancellationToken).ConfigureAwait(false)
            ?? Ok($"Advanced download for '{item.Title}' queued.");
    }

    private BadRequestObjectResult InvalidItem() => BadRequest(new ApiErrorDto(ApiErrorId.InvalidItem, "Ungültiges Element für den Download bereitgestellt (keine Video-URL)."));

    /// <summary>
    /// Creates the job of a download by hand and queues it.
    /// </summary>
    /// <returns>The error, or null if the job was queued.</returns>
    private async Task<IActionResult?> QueueAsync(ResultItemDto item, JobSettings settings, PluginConfiguration config, CancellationToken cancellationToken)
    {
        var videoInfo = await _enrichmentService.DescribeSingleItemAsync(item, cancellationToken).ConfigureAwait(false);
        if (videoInfo == null)
        {
            _logger.LogError("Could not parse video info for item: {Title}", item.Title);
            return BadRequest(new ApiErrorDto(ApiErrorId.ParseError, "Video-Informationen konnten nicht analysiert werden."));
        }

        var version = new PlannedVersion(item, DownloadPlanner.PlanManualDownload(videoInfo));
        var result = await _jobFactory.CreateAsync(version, settings, cancellationToken).ConfigureAwait(false);
        if (result.Job is not { } job)
        {
            _logger.LogError("Cannot download item: {Title}: {Reason}", item.Title, result.Text);
            return result.Failure switch
            {
                JobFailure.NoVideoUrl => InvalidItem(),
                JobFailure.VideoNotReady => BadRequest(new ApiErrorDto(ApiErrorId.InvalidPath, "Das Video dazu lädt noch oder kann gerade nicht gelesen werden. Bitte versuche es später erneut.")),
                _ => BadRequest(new ApiErrorDto(ApiErrorId.InvalidPath, "Download-Pfade konnten nicht generiert werden.")),
            };
        }

        var directory = Path.GetDirectoryName(job.DownloadItems.First().DestinationPath)!;
#pragma warning disable CA3003 // A path chosen by the user was validated before
        var free = FileDownloader.GetDiskSpace(directory);
#pragma warning restore CA3003
        if (free is null && !config.Maintenance.AllowDownloadOnUnknownDiskSpace)
        {
            _logger.LogError("The free disk space at {Path} is unknown, not starting the download for item: {Title}", directory, item.Title);
            return BadRequest(new ApiErrorDto(ApiErrorId.InsufficientDiskSpace, DiskSpaceGuard.DescribeUnknownSpace(directory)));
        }

        if (free < config.Download.MinFreeDiskSpaceBytes)
        {
            _logger.LogError("Not enough free disk space to start download for item: {Title} at {Path}", item.Title, directory);
            return BadRequest(new ApiErrorDto(ApiErrorId.InsufficientDiskSpace, "Nicht genügend freier Speicherplatz, um den Download zu starten."));
        }

        _logger.LogInformation("Manual download requested for item: {Title}", item.Title);
        return _downloadQueueManager.QueueJob(job) == QueueResult.NameTaken
            ? BadRequest(new ApiErrorDto(ApiErrorId.InvalidPath, "Unter diesem Namen lädt gerade eine andere Sprache. Bitte versuche es später erneut oder wähle einen anderen Namen."))
            : null;
    }
}
