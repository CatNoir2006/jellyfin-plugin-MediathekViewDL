using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Service for handling file name building operations.
/// </summary>
public class FileNameBuilderService : IFileNameBuilderService
{
    private readonly ILogger<FileNameBuilderService> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILibraryManager _libraryManager;

    // Invalid characters for file names on most file systems
    private readonly char[] _invalidFileNameChars = Path.GetInvalidFileNameChars().Concat(new char[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToArray();

    private readonly char[] _invalidFolderNameChars = Path.GetInvalidPathChars().Concat(new char[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToArray();

    /// <summary>
    /// Initializes a new instance of the <see cref="FileNameBuilderService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="libraryManager">The library manager.</param>
    public FileNameBuilderService(
        ILogger<FileNameBuilderService> logger,
        IConfigurationProvider configurationProvider,
        ILibraryManager libraryManager)
    {
        _logger = logger;
        _configurationProvider = configurationProvider;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public DownloadPaths GenerateDownloadPaths(DownloadPlan plan, DownloadContext context)
    {
        var paths = new DownloadPaths();

        string targetDirectory = BuildDirectoryName(plan, context);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return paths;
        }

        paths.MainType = plan.FileType;
        paths.DirectoryPath = targetDirectory;
        paths.MainFilePath = Path.Combine(paths.DirectoryPath, BuildFileName(plan, plan.FileType));
        paths.SubtitleFilePath = Path.Combine(targetDirectory, BuildFileName(plan, FileType.Subtitle));
        paths.NfoFilePath = Path.ChangeExtension(paths.MainFilePath, ".nfo");

        return paths;
    }

    /// <inheritdoc />
    public string GetSubtitlePath(DownloadPlan plan, DownloadPaths paths, SubtitleUrlDto subtitle)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(subtitle);

        // Jellyfin takes a subtitle for a video if its name begins with that of the video. A soundtrack belongs to the main
        // video, which has no language in its name.
        var name = plan.FileType == FileType.Audio ? SanitizeFileName(BuildBaseName(plan)) : Path.GetFileNameWithoutExtension(paths.MainFilePath);
        var kind = subtitle.Kind switch
        {
            SubtitleKind.Forced => ".forced",
            SubtitleKind.HearingImpaired => ".sdh",
            _ => string.Empty,
        };

        // The ARD has both formats. With the same name, the second one would count as already there.
        var extension = subtitle.Type == SubtitleType.TTML ? ".ttml" : ".vtt";
        return Path.Combine(paths.DirectoryPath, $"{name}.{subtitle.Language}{kind}{extension}");
    }

    /// <inheritdoc />
    public string SanitizeFileName(string fileName)
    {
        return string.Join("_", fileName.Split(_invalidFileNameChars));
    }

    /// <inheritdoc />
    public string SanitizeDirectoryName(string directoryName)
    {
        return string.Join("_", directoryName.Split(_invalidFolderNameChars));
    }

    /// <inheritdoc />
    public string GetSubscriptionBaseDirectory(Subscription subscription, DownloadContext context)
    {
        return GetSubscriptionBaseDirectories(subscription, context).FirstOrDefault() ?? string.Empty;
    }

    /// <inheritdoc />
    public IEnumerable<string> GetSubscriptionBaseDirectories(Subscription subscription, DownloadContext context)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return Enumerable.Empty<string>();
        }

        var results = new List<string>();

        if (!string.IsNullOrWhiteSpace(subscription.Download.DownloadPath))
        {
            results.Add(subscription.Download.DownloadPath);
            return results;
        }

        string subscriptionPath = SanitizeDirectoryName(subscription.Name);

        // Path for Shows
        string showDefault = GetDefaultPathForContext(config, context, true);
        if (!string.IsNullOrWhiteSpace(showDefault))
        {
            results.Add(Path.Combine(showDefault, subscriptionPath));
        }

        // Path for Movies
        string movieDefault = GetDefaultPathForContext(config, context, false);
        if (!string.IsNullOrWhiteSpace(movieDefault))
        {
            if (config.Paths.UseTopicForMoviePath || subscription.Download.AlwaysCreateSubfolder)
            {
                results.Add(Path.Combine(movieDefault, subscriptionPath));
            }
            else
            {
                results.Add(movieDefault);
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a sanitized file name.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="targetType">The FileType we want.</param>
    /// <returns>The sanitized file name.</returns>
    private string BuildFileName(DownloadPlan plan, FileType targetType)
    {
        var fileName = BuildBaseName(plan);
        if (targetType != FileType.Subtitle)
        {
            // Jellyfin only takes a soundtrack for a video if its name is that of the video, followed by a dot.
            var separator = targetType == FileType.Audio ? "." : " ";
            if (plan.HasAudiodescription)
            {
                fileName += separator + "[AD]";
            }

            if (plan.HasSignLanguage)
            {
                fileName += separator + "[DGS]";
            }

            // Without a marker, a plain-language version got the same name as the regular one.
            if (plan.HasClearLanguage)
            {
                fileName += separator + "[KS]";
            }
        }

        fileName += targetType == FileType.Subtitle ? GetSubtitleLanguage(plan) : targetType == FileType.Video && plan.IsMainVideo ? string.Empty : $".{plan.Language}";

        switch (targetType)
        {
            case FileType.Subtitle:
                fileName += plan.SubtitleType == SubtitleType.WEBVTT ? ".vtt" : ".ttml";
                break;
            case FileType.Strm:
                fileName += ".strm";
                break;
            case FileType.Video:
                fileName += ".mkv";
                break;
            case FileType.Audio:
                fileName += plan.IsDefaultTrack ? ".default.mka" : ".mka";
                break;
            default:
                _logger.LogError("Unknown file type '{TargetType}' for File '{FileName}'.", targetType, plan.Title);
                break;
        }

        return SanitizeFileName(fileName);
    }

    // Jellyfin takes the last code for the language. The one before keeps the subtitles of several versions apart:
    // "Folge.und.deu.vtt" are German ones for the original.
    private static string GetSubtitleLanguage(DownloadPlan plan) => plan switch
    {
        { SubtitleLanguage: null } => $".{plan.Language}",
        { FileType: FileType.Video, IsMainVideo: true } => $".{plan.SubtitleLanguage}",
        { FileType: not FileType.Video } when plan.SubtitleLanguage == plan.Language => $".{plan.Language}",
        _ => $".{plan.Language}.{plan.SubtitleLanguage}",
    };

    // Number and title, without what tells the versions apart
    private static string BuildBaseName(DownloadPlan plan)
    {
        if (plan.KnownVideoPath is { } video)
        {
            return Path.GetFileNameWithoutExtension(video);
        }

        var name = plan.FileNumber is null ? plan.FileTitle : $"{plan.FileNumber} - {plan.FileTitle}";

        // Without the part, both halves of a split episode got the same name and only one ever arrived.
        // "part2" at the end is what Jellyfin looks for to play them as one episode. A title that
        // still has the number (original title kept) needs nothing added.
        if (plan.PartNumber is { } part && !plan.FileTitle.Contains($"({part})", StringComparison.Ordinal))
        {
            name += $" - part{part}";
        }

        return name;
    }

    /// <summary>
    /// Builds the target directory name.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="context">The download context.</param>
    /// <returns>The target directory name. Returns an empty string if no valid path is configured.</returns>
    private string BuildDirectoryName(DownloadPlan plan, DownloadContext context)
    {
        if (Path.GetDirectoryName(plan.KnownVideoPath) is { Length: > 0 } knownDirectory)
        {
            return knownDirectory;
        }

        var config = _configurationProvider.ConfigurationOrNull;

        if (config == null)
        {
            _logger.LogWarning("Plugin configuration not avilable. Cant build config paths.");
            return string.Empty;
        }

        var isMovie = plan.Kind == PlanKind.Movie;
        var targetPath = plan.DownloadDirectory;
        if (targetPath is null)
        {
            string defaultPath = GetDefaultPathForContext(config, context, !isMovie);
            if (string.IsNullOrWhiteSpace(defaultPath))
            {
                _logger.LogError("No default download path configured for {Context} {Kind}. Cannot build directory name for '{SeriesName}' and item '{Title}'.", context, plan.Kind, plan.SeriesName, plan.Title);
                return string.Empty;
            }

            targetPath = !isMovie || config.Paths.UseTopicForMoviePath || plan.AlwaysCreateSubfolder
                ? Path.Combine(defaultPath, SanitizeDirectoryName(plan.SeriesName))
                : defaultPath;
        }

        if (plan.SeasonFolder is { } season)
        {
            targetPath = Path.Combine(targetPath, $"Staffel {season}");
        }

        return plan.Kind switch
        {
            PlanKind.Trailer => Path.Combine(targetPath, "trailers"),
            PlanKind.Interview => Path.Combine(targetPath, "interviews"),
            PlanKind.Extra => Path.Combine(targetPath, "extras"),
            PlanKind.Movie => Path.Combine(targetPath, SanitizeDirectoryName(plan.Title)),
            _ => targetPath,
        };
    }

    private string GetDefaultPathForContext(PluginConfiguration? config, DownloadContext context, bool isShow)
    {
        if (config == null)
        {
            return string.Empty;
        }

        string path = context switch
        {
            DownloadContext.Manual => isShow ? config.Paths.DefaultManualShowPath : config.Paths.DefaultManualMoviePath,
            DownloadContext.Subscription => isShow ? config.Paths.DefaultSubscriptionShowPath : config.Paths.DefaultSubscriptionMoviePath,
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(path))
        {
            path = config.Paths.DefaultDownloadPath;
        }

        return path;
    }

    /// <inheritdoc />
    public bool IsPathSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return false;
        }

        try
        {
            var normalizedPath = Path.GetFullPath(path);
            var normalizedPathWithSeparator = normalizedPath.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedPath
                : normalizedPath + Path.DirectorySeparatorChar;

            var allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Add paths from configuration
            void AddIfNotNull(string? p)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    try
                    {
                        var fullPath = Path.GetFullPath(p);
                        if (!fullPath.EndsWith(Path.DirectorySeparatorChar))
                        {
                            fullPath += Path.DirectorySeparatorChar;
                        }

                        allowedPaths.Add(fullPath);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error adding config path {Path} to allowed paths.", p);
                    }
                }
            }

            AddIfNotNull(config.Paths.DefaultDownloadPath);
            AddIfNotNull(config.Paths.DefaultSubscriptionShowPath);
            AddIfNotNull(config.Paths.DefaultSubscriptionMoviePath);
            AddIfNotNull(config.Paths.DefaultManualShowPath);
            AddIfNotNull(config.Paths.DefaultManualMoviePath);
            AddIfNotNull(config.Paths.TempDownloadPath);

            foreach (var sub in config.Subscriptions)
            {
                AddIfNotNull(sub.Download.DownloadPath);
            }

            // Add paths from Jellyfin libraries
            var virtualFolders = _libraryManager.GetVirtualFolders(false);
            if (virtualFolders != null)
            {
                foreach (var folder in virtualFolders)
                {
                    if (folder?.Locations != null && folder.CollectionType != CollectionTypeOptions.boxsets)
                    {
                        foreach (var folderPath in folder.Locations)
                        {
                            AddIfNotNull(folderPath);
                        }
                    }
                }
            }

            return allowedPaths.Any(allowed => normalizedPathWithSeparator.StartsWith(allowed, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating path safety for: {Path}", path);
            return false;
        }
    }
}
