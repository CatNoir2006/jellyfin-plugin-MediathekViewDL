using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Interface for the FileNameBuilderService.
/// </summary>
public interface IFileNameBuilderService
{
    /// <summary>
    /// Generates all necessary download paths.
    /// </summary>
    /// <param name="plan">The plan with the settings of the subscription already applied.</param>
    /// <param name="context">The download context.</param>
    /// <returns>A <see cref="DownloadPaths"/> object containing all generated paths.</returns>
    DownloadPaths GenerateDownloadPaths(DownloadPlan plan, DownloadContext context);

    /// <summary>
    /// Gets the path of a subtitle whose language and purpose are known.
    /// </summary>
    /// <param name="plan">The plan of the version it is downloaded with.</param>
    /// <param name="paths">The paths of the version.</param>
    /// <param name="subtitle">The subtitle.</param>
    /// <returns>The path, e.g. "S02E06 - Title.deu.forced.vtt".</returns>
    string GetSubtitlePath(DownloadPlan plan, DownloadPaths paths, SubtitleUrlDto subtitle);

    /// <summary>
    /// Sanitizes a string to be used as a file name.
    /// </summary>
    /// <param name="fileName">The file name to sanitize.</param>
    /// <returns>A sanitized file name.</returns>
    string SanitizeFileName(string fileName);

    /// <summary>
    /// Sanitizes a string to be used as a directory name.
    /// </summary>
    /// <param name="directoryName">The directory name to sanitize.</param>
    /// <returns>A sanitized directory name.</returns>
    string SanitizeDirectoryName(string directoryName);

    /// <summary>
    /// Gets the base directory for a subscription.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="context">The download context.</param>
    /// <returns>The base directory path.</returns>
    string GetSubscriptionBaseDirectory(Subscription subscription, DownloadContext context);

    /// <summary>
    /// Gets all possible base directories for a subscription (e.g., both Show and Movie paths).
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="context">The download context.</param>
    /// <returns>A collection of base directory paths.</returns>
    IEnumerable<string> GetSubscriptionBaseDirectories(Subscription subscription, DownloadContext context);

    /// <summary>
    /// Validates if a path is safe to write to (within configured download directories or Jellyfin libraries).
    /// </summary>
    /// <param name="path">The path to validate.</param>
    /// <returns>True if the path is safe, false otherwise.</returns>
    bool IsPathSafe(string path);
}
