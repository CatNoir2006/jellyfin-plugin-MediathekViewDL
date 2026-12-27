using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;

/// <summary>
/// Handler for extracting audio directly from a video URL via FFmpeg.
/// </summary>
public class AudioExtractionHandler : IDownloadHandler
{
    /// <summary>
    /// The code for "a language without a code". Jellyfin takes the first soundtrack in the language the user prefers, and those
    /// next to the video come first: with "deu", the audio description would play instead of the normal sound. The same goes for
    /// the mark of the original. Its title still tells the language.
    /// </summary>
    private const string UncodedLanguage = "mis";

    private readonly ILogger<AudioExtractionHandler> _logger;
    private readonly IFFmpegService _ffmpegService;
    private readonly IConfigurationProvider _configProvider;
    private readonly IServerApplicationPaths _appPaths;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioExtractionHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="configProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths.</param>
    public AudioExtractionHandler(
        ILogger<AudioExtractionHandler> logger,
        IFFmpegService ffmpegService,
        IConfigurationProvider configProvider,
        IServerApplicationPaths appPaths)
    {
        _logger = logger;
        _ffmpegService = ffmpegService;
        _configProvider = configProvider;
        _appPaths = appPaths;
    }

    /// <inheritdoc />
    public bool CanHandle(DownloadType downloadType)
    {
        return downloadType == DownloadType.AudioExtraction;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(DownloadItem item, DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting audio for '{Title}' to '{Path}'.", job.Title, item.DestinationPath);
        var tempPath = TempFileHelper.GetTempFilePath(item.DestinationPath, ".mka", _configProvider, _appPaths, _logger);
        try
        {
            var itemInfo = job.ItemInfo;
            var kind = AudioTrackTitle.For(itemInfo);
            var res = await _ffmpegService.ExtractAudioFromWebAsync(
                item.SourceUrl,
                tempPath,
                kind is null ? itemInfo.Language : UncodedLanguage,
                kind is null && (itemInfo.IsOriginal ?? itemInfo.Language != "deu"),
                itemInfo.HasAudiodescription,
                kind is null ? null : $"{kind} ({LanguageName.Get(itemInfo.Language)})",
                job.MediaMetadata,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!res)
            {
                return false;
            }

            await TempFileHelper.MoveAsync(tempPath, item.DestinationPath, _logger).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract or move audio file for {DestinationPath}", item.DestinationPath);
            return false;
        }
        finally
        {
            await TempFileHelper.DeleteAsync(tempPath, _logger).ConfigureAwait(false);
        }
    }
}
