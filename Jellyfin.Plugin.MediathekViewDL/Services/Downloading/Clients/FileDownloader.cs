using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Service for downloading files from a URL.
/// </summary>
public class FileDownloader : IFileDownloader
{
    /// <summary>
    /// The name of the HTTP client for requests to the broadcasters.
    /// </summary>
    internal const string HttpClientName = "FileDownloaderClient";

    private readonly ILogger<FileDownloader> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IServerApplicationPaths _appPaths;

    private static readonly AsyncRetryPolicy<HttpResponseMessage> _resiliencePolicy = Policy
        .Handle<HttpRequestException>()
        .OrResult<HttpResponseMessage>(r => (int)r.StatusCode >= 500 || r.StatusCode == System.Net.HttpStatusCode.RequestTimeout)
        .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));

    /// <summary>
    /// Initializes a new instance of the <see cref="FileDownloader"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="httpClientFactory">The http client factory.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths (fallback location for temporary files).</param>
    public FileDownloader(ILogger<FileDownloader> logger, IHttpClientFactory httpClientFactory, IConfigurationProvider configurationProvider, IServerApplicationPaths appPaths)
    {
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _configurationProvider = configurationProvider;
        _appPaths = appPaths;
    }

    /// <summary>
    /// Gets how long to wait for the next piece of a file. The limit of the HTTP client ends with the headers.
    /// </summary>
    internal TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Downloads a file from a URL to a specified destination path.
    /// </summary>
    /// <param name="fileUrl">The URL of the file to download.</param>
    /// <param name="destinationPath">The full path where the file should be saved.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the download was successful, otherwise false.</returns>
    public async Task<bool> DownloadFileAsync(string fileUrl, string destinationPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var pluginConfig = _configurationProvider.ConfigurationOrNull;

        // Validate file URL
        if (string.IsNullOrWhiteSpace(fileUrl))
        {
            _logger.LogError("File URL cannot be null or empty.");
            return false;
        }

        // Validate destination path
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            _logger.LogError("Destination path cannot be null or empty for URL: {FileUrl}", fileUrl);
            return false;
        }

        // Validate plugin configuration
        if (pluginConfig is null)
        {
            _logger.LogError("Plugin configuration is not available.");
            return false;
        }

        // Check if the domain is allowed
        var domainAllowed = CheckDomainAllowed(fileUrl, pluginConfig, pluginConfig.Network.AllowUnknownDomains);
        if (!pluginConfig.Network.AllowUnknownDomains && !domainAllowed)
        {
            _logger.LogError("Download from unknown domain is not allowed: {FileUrl}", fileUrl);
            return false;
        }

        _logger.LogInformation("Starting download of '{FileUrl}' to '{DestinationPath}'", fileUrl, destinationPath);

        string? partialPath = null;
        try
        {
            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var diskSpace = GetDiskSpace(destinationPath);

            if (diskSpace == null)
            {
                if (pluginConfig.Maintenance.AllowDownloadOnUnknownDiskSpace)
                {
                    _logger.LogWarning("Could not determine available disk space for '{DestinationPath}'. Proceeding with download as configured.", destinationPath);
                }
                else
                {
                    _logger.LogError("Could not determine available disk space for '{DestinationPath}'. Download blocked. Enable 'Allow download on unknown disk space' in settings to bypass this check.", destinationPath);
                    return false;
                }
            }
            else
            {
                // Check if there is enough disk space before starting the download
                if (diskSpace < pluginConfig.Download.MinFreeDiskSpaceBytes)
                {
                    _logger.LogError(
                        "Insufficient disk space to download '{FileUrl}' to '{DestinationPath}'. Required: {RequiredBytes} bytes, Available: {AvailableBytes} bytes.",
                        fileUrl,
                        destinationPath,
                        pluginConfig.Download.MinFreeDiskSpaceBytes,
                        diskSpace);
                    return false;
                }
            }

            var httpClient = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await _resiliencePolicy.ExecuteAsync(
                async ct => await httpClient.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Download of '{FileUrl}' failed with status code {StatusCode}", fileUrl, response.StatusCode);
                return false;
            }

            var totalBytes = response.Content.Headers.ContentLength ?? -1;
            // Check disk space again considering the file size
            if (totalBytes != -1 && diskSpace != null)
            {
                var requiredSpace = totalBytes + pluginConfig.Download.MinFreeDiskSpaceBytes;

                if (diskSpace < requiredSpace)
                {
                    _logger.LogError(
                        "Not enough disk space to download '{FileUrl}' to '{DestinationPath}'. " +
                        "Required: {RequiredBytes} bytes (File: {FileSize} + MinFree: {MinFree}), " +
                        "Available: {AvailableBytes}.",
                        fileUrl,
                        destinationPath,
                        requiredSpace,
                        totalBytes,
                        pluginConfig.Download.MinFreeDiskSpaceBytes,
                        diskSpace);

                    return false;
                }
            }

            var receivedBytes = 0L;
            Memory<byte> buffer = new byte[8192];

            // Written to a temporary file first and moved into place only when complete: the
            // DownloadManager skips files that already exist, so a file left half-written by a dropped
            // connection was taken as "already there" by every later run and stayed broken for good.
            // Named like the video downloads' temporary files, so the cleanup task finds leftovers.
            partialPath = TempFileHelper.GetTempFilePath(destinationPath, Path.GetExtension(destinationPath), _configurationProvider, _appPaths, _logger);

#pragma warning disable CA2007 // Do not await a Task
            await using (var fileStream = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                // A connection that breaks off silently would block the queue for ever.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken);

                await using (stream)
                {
                    while (true)
                    {
                        timeout.CancelAfter(ReadTimeout);
                        var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (read == 0)
                        {
                            break;
                        }

                        await fileStream.WriteAsync(buffer.Slice(0, read), cancellationToken).ConfigureAwait(false);
                        receivedBytes += read;
                        if (totalBytes != -1)
                        {
                            progress?.Report((double)receivedBytes / totalBytes * 100);
                        }
                    }
                }
            }
#pragma warning restore CA2007 // Do not await a Task

            // The server may close the connection early without an error.
            if (totalBytes != -1 && receivedBytes != totalBytes)
            {
                _logger.LogError("Download of '{FileUrl}' broke off after {Received} of {Total} bytes.", fileUrl, receivedBytes, totalBytes);
                return false;
            }

            await TempFileHelper.MoveAsync(partialPath, destinationPath, _logger, overwrite: true).ConfigureAwait(false);
            _logger.LogInformation("Successfully downloaded '{DestinationPath}'.", destinationPath);
            return true;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP request failed during download of '{FileUrl}': {Message}", fileUrl, ex.Message);
            return false;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "File system error during download of '{FileUrl}' to '{DestinationPath}': {Message}", fileUrl, destinationPath, ex.Message);
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError("Download of '{FileUrl}' failed: the server stopped sending.", fileUrl);
            return false;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Download of '{FileUrl}' to '{DestinationPath}' was cancelled.", fileUrl, destinationPath);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unexpected error occurred during download of '{FileUrl}': {Message}", fileUrl, ex.Message);
            return false;
        }
        finally
        {
            // Whatever went wrong, no partial file is left behind.
            if (partialPath is not null && File.Exists(partialPath))
            {
                try
                {
                    File.Delete(partialPath);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Could not delete the partial file '{Path}'.", partialPath);
                }
            }
        }
    }

    /// <summary>
    /// Generates a streaming URL file (.strm) at the specified destination path.
    /// If <paramref name="metadata"/> is provided, the metadata is appended as a comment line
    /// in the format <c># MediathekViewDL-Metadata: {json}</c> below the URL.
    /// </summary>
    /// <param name="fileUrl">The URL to be written into the streaming URL file.</param>
    /// <param name="destinationPath">The file path where the streaming URL file will be created.</param>
    /// <param name="cancellationToken">The cancellation token to cancel the operation.</param>
    /// <param name="metadata">Optional metadata to append to the .strm file as a comment.</param>
    /// <returns>True if the streaming URL file was successfully created, otherwise false.</returns>
    public async Task<bool> GenerateStreamingUrlFileAsync(string fileUrl, string destinationPath, CancellationToken cancellationToken, MediaMetadata? metadata = null)
    {
        try
        {
            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var content = fileUrl;
            if (metadata is not null)
            {
                var json = MediaMetadataKeys.Serialize(metadata);
                content = string.Concat(fileUrl, Environment.NewLine, MediaMetadataKeys.StrmCommentPrefix, json);
            }

            await File.WriteAllTextAsync(destinationPath, content, cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("Successfully created streaming URL file at '{DestinationPath}'.", destinationPath);
            return true;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "File system error during creation of streaming URL file at '{DestinationPath}': {Message}", destinationPath, ex.Message);
            return false;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Creation of streaming URL file at '{DestinationPath}' was cancelled.", destinationPath);
            // Clean up partially created file
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unexpected error occurred during creation of streaming URL file at '{DestinationPath}': {Message}", destinationPath, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Gets the available free disk space in bytes for the drive containing the specified path.
    /// </summary>
    /// <param name="path">The path to check disk space for.</param>
    /// <returns>The available free disk space in bytes, or null if it could not be determined.</returns>
    public static long? GetDiskSpace(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0;
        }

        // The folders of a new series do not exist yet, neither its own nor that of the season.
        var directory = Path.GetFullPath(path);
#pragma warning disable CA3003 // The path is provieded by the Admin. Also there should be no issue with directory traversal. As we only check disk space, this is acceptable.
        while (!Directory.Exists(directory))
#pragma warning restore CA3003
        {
            directory = Path.GetDirectoryName(directory);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return 0;
            }
        }

        try
        {
            var drive = new DriveInfo(directory);
            return drive.AvailableFreeSpace;
        }
        catch (Exception)
        {
            // This can happen for UNC paths, etc.
            return null;
        }
    }

    private bool CheckDomainAllowed(string fileUrl, PluginConfiguration pluginConfig, bool isWarningOnly = false)
    {
        if (!Uri.TryCreate(fileUrl, UriKind.Absolute, out var uriResult))
        {
            _logger.Log(isWarningOnly ? LogLevel.Warning : LogLevel.Error, "Invalid URL: {FileUrl}", fileUrl);
            return false;
        }

        var host = uriResult.Host;

        // Extract the top-level domain for validation
        var hostParts = host.Split('.');
        if (hostParts.Length < 2)
        {
            _logger.Log(isWarningOnly ? LogLevel.Warning : LogLevel.Error, "Invalid host in URL: {Host}", host);
            return false;
        }

        var topDomain = string.Join('.', hostParts[^2..]);

        if (!pluginConfig.AllowedDomains.Contains(topDomain))
        {
            _logger.Log(isWarningOnly ? LogLevel.Warning : LogLevel.Error, "Domain '{Domain}' is not allowed.", topDomain);
            return false;
        }

        return true;
    }
}
