using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Finishing;

/// <inheritdoc />
/// <remarks>
/// Has to be a single instance: it remembers whether there are files the library does not know yet.
/// </remarks>
public class DownloadFinisher : IDownloadFinisher
{
    private readonly INfoService _nfoService;
    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly ILibraryManager _libraryManager;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILogger<DownloadFinisher> _logger;

    // 1 while there are files that were not scanned yet.
    private int _hasUnscannedFiles;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadFinisher"/> class.
    /// </summary>
    /// <param name="nfoService">The NFO service.</param>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="libraryManager">Jellyfin's library.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="logger">The logger.</param>
    public DownloadFinisher(
        INfoService nfoService,
        IDownloadHistoryRepository historyRepository,
        ILibraryManager libraryManager,
        IConfigurationProvider configurationProvider,
        ILogger<DownloadFinisher> logger)
    {
        _nfoService = nfoService;
        _historyRepository = historyRepository;
        _libraryManager = libraryManager;
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<FinishResult> FinishAsync(DownloadJob job, DownloadJobResult result, Guid? subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(result);

        // The subtitle does not matter for the NFO file: if it fails for good, the video would never get one.
        var hasMainFile = result.ItemResults.Any(item => item.Success && item.JobType != DownloadType.SubtitleDownload);
        var needsNfo = hasMainFile && job.NfoMetadata is { } nfo && !File.Exists(nfo.FilePath);
        var hasNewNfo = needsNfo && _nfoService.CreateNfo(job.NfoMetadata!);

        // Before the history, which can fail. A file from an earlier run is not new: otherwise every run would scan
        // as long as the subtitle fails.
        if (hasNewNfo || result.ItemResults.Any(item => item is { Success: true, Skipped: false }))
        {
            Volatile.Write(ref _hasUnscannedFiles, 1);
        }

        if (needsNfo && !hasNewNfo)
        {
            return new FinishResult(false, "Die NFO-Datei konnte nicht geschrieben werden.");
        }

        if (!result.Success)
        {
            return new FinishResult(false);
        }

        // Only now: what is in the history is never tried again.
        foreach (var (itemId, videoUrl) in job.ReplacedItems)
        {
            // Without a path: there is no file of its own.
            await _historyRepository.AddAsync(videoUrl, itemId, subscriptionId ?? Guid.Empty, string.Empty, job.Title, job.ItemInfo.Language).ConfigureAwait(false);
        }

        foreach (var item in job.DownloadItems)
        {
            await _historyRepository.AddAsync(
                item.SourceUrl,
                job.ItemId,
                subscriptionId ?? Guid.Empty,
                item.DestinationPath,
                job.Title,
                job.ItemInfo.Language).ConfigureAwait(false);
        }

        return new FinishResult(true);
    }

    /// <inheritdoc />
    public void ScanLibrary()
    {
        // Two jobs that end close together both ask for a scan, but only the first of them finds unscanned files.
        if (_configurationProvider.ConfigurationOrNull?.Download.ScanLibraryAfterDownload != true
            || Interlocked.Exchange(ref _hasUnscannedFiles, 0) == 0)
        {
            return;
        }

        _logger.LogInformation("Triggering library scan (all downloads finished).");
        _libraryManager.QueueLibraryScan();
    }
}
