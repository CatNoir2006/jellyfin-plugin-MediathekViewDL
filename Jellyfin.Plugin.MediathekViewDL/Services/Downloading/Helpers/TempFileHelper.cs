using System;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

internal static class TempFileHelper
{
    public static string GetTempFilePath(
        string? destinationPath,
        string? extension,
        IConfigurationProvider configProvider,
        IServerApplicationPaths appPaths,
        ILogger logger)
    {
        var config = configProvider.ConfigurationOrNull;
        var tempDir = config?.Paths.TempDownloadPath;

        // 1. If TempDownloadPath is configured, use it.
        if (!string.IsNullOrWhiteSpace(tempDir))
        {
            if (!Directory.Exists(tempDir))
            {
                try
                {
                    Directory.CreateDirectory(tempDir);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Could not create configured temp directory '{TempDir}'. Falling back to system temp.", tempDir);
                    tempDir = null; // Fallback
                }
            }
        }

        // 2. If no configured temp dir, and destination provided (implied "empty = use destination" from HTML desc)
        if (string.IsNullOrWhiteSpace(tempDir) && !string.IsNullOrWhiteSpace(destinationPath))
        {
            var destDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                tempDir = destDir;
                if (!Directory.Exists(tempDir))
                {
                    try
                    {
                        Directory.CreateDirectory(tempDir);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Could not create temp directory '{TempDir}'. Falling back to system temp.", tempDir);
                        tempDir = null;
                    }
                }
            }
        }

        // 3. Fallback to System Temp (Jellyfin Temp)
        if (string.IsNullOrWhiteSpace(tempDir))
        {
            tempDir = appPaths.TempDirectory;
        }

        return GetTempFilePath(tempDir, extension);
    }

    /// <summary>
    /// Moves a finished file to its place. To another drive it is copied, and if that breaks off, half a file stays there. Under
    /// its final name it would count as downloaded for ever, so it only gets that name once it is complete.
    /// </summary>
    /// <param name="tempPath">The temporary file.</param>
    /// <param name="destinationPath">Where it belongs. The folder has to exist.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="overwrite">Whether to replace a file that is already there.</param>
    /// <param name="move">Moves the file to the other folder, null for the normal way.</param>
    /// <returns>A task that ends when the file is in its place.</returns>
    public static async Task MoveAsync(string tempPath, string destinationPath, ILogger logger, bool overwrite = false, Action<string, string>? move = null)
    {
        var arrived = GetTempFilePath(Path.GetDirectoryName(destinationPath) ?? string.Empty, Path.GetExtension(destinationPath));
        try
        {
            // On the same drive, both only change the name.
            (move ?? File.Move)(tempPath, arrived);
            File.Move(arrived, destinationPath, overwrite);
        }
        finally
        {
            await DeleteAsync(arrived, logger).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes a temporary file, if there is one. On Windows, a file can stay locked for up to half a second after
    /// ffmpeg was killed, so this is tried for five seconds.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="attempts">How often to try it.</param>
    /// <returns>A task that ends when the file is deleted or the last attempt failed.</returns>
    public static async Task DeleteAsync(string path, ILogger logger, int attempts = 20)
    {
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (Exception ex) when (attempt < attempts && ex is (IOException or UnauthorizedAccessException))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete temporary file {TempPath}", path);
                return;
            }
        }
    }

    // The cleanup task finds the files by this extension.
    private static string GetTempFilePath(string directory, string? extension) => Path.Combine(directory, $"{Guid.NewGuid()}{extension}.mvdl-tmp");
}
