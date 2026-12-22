using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediathekView.Api.Models;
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
    public DownloadPaths GenerateDownloadPaths(VideoInfo videoInfo, Subscription subscription, DownloadContext context, FileType? forceType = null)
    {
        var paths = new DownloadPaths();

        string targetDirectory = BuildDirectoryName(videoInfo, subscription, context);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return paths;
        }

        paths.MainType = forceType ?? GetTargetMainType(videoInfo, subscription);

        paths.DirectoryPath = targetDirectory;
        var mainFile = BuildFileName(videoInfo, subscription, paths.MainType);
        paths.MainFilePath = Path.Combine(paths.DirectoryPath, mainFile);
        paths.SubtitleFilePath = Path.Combine(targetDirectory, BuildFileName(videoInfo, subscription, FileType.Subtitle));
        paths.NfoFilePath = Path.ChangeExtension(paths.MainFilePath, ".nfo");

        return paths;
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
    /// Builds a sanitized file name for the given video info and subscription.
    /// </summary>
    /// <param name="videoInfo">The video information.</param>
    /// <param name="subscription">The subscription settings.</param>
    /// <param name="targetType">The FileType we want.</param>
    /// <returns>The sanitized file name.</returns>
    private string BuildFileName(VideoInfo videoInfo, Subscription subscription, FileType targetType)
    {
        string fileNamePart = videoInfo switch
        {
            _ when subscription.Metadata.KeepOriginalTitle => string.Empty,
            { IsShow: true, HasSeasonEpisodeNumbering: true } when subscription.Metadata.ThreeDigitEpisodeNumbers => $"S{videoInfo.SeasonNumber!.Value:D2}E{videoInfo.EpisodeNumber!.Value:D3}",
            { IsShow: true, HasSeasonEpisodeNumbering: true } => $"S{videoInfo.SeasonNumber!.Value:D2}E{videoInfo.EpisodeNumber!.Value:D2}",
            { IsShow: true, HasAbsoluteNumbering: true } => $"{videoInfo.AbsoluteEpisodeNumber!.Value:D3}",
            _ => string.Empty
        };

        // The suffix belongs to the file name only; the NFO keeps the bare title. A title that
        // already ends with it (the broadcaster sent it along) does not get it a second time.
        var title = AppendFileNameSuffix(videoInfo.Title, subscription.Metadata.FileNameSuffix);
        fileNamePart = string.IsNullOrWhiteSpace(fileNamePart) ? title : $"{fileNamePart} - {title}";

        // Without the part, both halves of a split episode got the same name and only one ever arrived.
        // "part2" at the end is what Jellyfin looks for to play them as one episode. A title that
        // still has the number (original title kept) needs nothing added.
        if (videoInfo.PartNumber is { } part && !title.Contains($"({part})", StringComparison.Ordinal))
        {
            fileNamePart += $" - part{part}";
        }

        if (targetType != FileType.Subtitle)
        {
            if (videoInfo.HasAudiodescription)
            {
                fileNamePart += " [AD]";
            }

            if (videoInfo.HasSignLanguage)
            {
                fileNamePart += " [DGS]";
            }

            // Without a marker, a plain-language version got the same name as the regular one.
            if (videoInfo.HasClearLanguage)
            {
                fileNamePart += " [KS]";
            }
        }

        if (videoInfo.Language != "deu" || targetType != FileType.Video)
        {
            fileNamePart += $".{videoInfo.Language}";
        }

        switch (targetType)
        {
            case FileType.Subtitle:
                fileNamePart += videoInfo.SubtitleType == SubtitleType.WEBVTT ? ".vtt" : ".ttml";
                break;
            case FileType.Strm:
                fileNamePart += ".strm";
                break;
            case FileType.Video:
                fileNamePart += ".mkv";
                break;
            case FileType.Audio:
                fileNamePart += ".mka";
                break;
            default:
                _logger.LogError("Unknown file type '{TargetType}' for File '{FileName}'.", targetType, videoInfo.Title);
                break;
        }

        string sanitizedTitle = SanitizeFileName(fileNamePart);
        return sanitizedTitle;
    }

    /// <summary>
    /// Appends the subscription's file name suffix to a title, unless the title already ends with it.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="suffix">The configured suffix, e.g. " - Die Trödel-Show mit Horst Lichter".</param>
    /// <returns>The title with the suffix.</returns>
    internal static string AppendFileNameSuffix(string title, string? suffix)
    {
        var trimmed = suffix?.TrimEnd();
        if (string.IsNullOrWhiteSpace(trimmed) || title.TrimEnd().EndsWith(trimmed.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return title;
        }

        // "- Die Trödel-Show" typed without the leading space would stick to the title.
        return char.IsWhiteSpace(trimmed[0]) ? title + trimmed : title + " " + trimmed;
    }

    /// <summary>
    /// Builds the target directory name based on video info and subscription settings.
    /// </summary>
    /// <param name="videoInfo">The video information.</param>
    /// <param name="subscription">The subscription settings.</param>
    /// <param name="context">The download context.</param>
    /// <returns>The target directory name. Returns an empty string if no valid path is configured.</returns>
    private string BuildDirectoryName(VideoInfo videoInfo, Subscription subscription, DownloadContext context)
    {
        var config = _configurationProvider.ConfigurationOrNull;

        if (config == null)
        {
            _logger.LogWarning("Plugin configuration not avilable. Cant build config paths.");
            return string.Empty;
        }

        string targetPath;
        if (string.IsNullOrWhiteSpace(subscription.Download.DownloadPath))
        {
            bool useShowDir = videoInfo.IsShow || subscription.Series.TreatNonEpisodesAsExtras;
            string defaultPath = GetDefaultPathForContext(config, context, useShowDir);
            string subscriptionPath = SanitizeDirectoryName(subscription.Name);
            if (string.IsNullOrWhiteSpace(defaultPath))
            {
                _logger.LogError("No default download path configured for {Context} {Type}. Cannot build directory name for subscription '{SubscriptionName}' and item '{Title}'.", context, videoInfo.IsShow ? "Show" : "Movie", subscription.Name, videoInfo.Title);
                return string.Empty;
            }

            if (useShowDir || config.Paths.UseTopicForMoviePath || subscription.Download.AlwaysCreateSubfolder)
            {
                targetPath = Path.Combine(defaultPath, subscriptionPath);
            }
            else
            {
                targetPath = defaultPath;
            }
        }
        else
        {
            targetPath = subscription.Download.DownloadPath;
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            _logger.LogError("No download path configured for subscription '{SubscriptionName}' or globally. Skipping item '{Title}'.", subscription.Name, videoInfo.Title);
            return string.Empty;
        }

        if (!subscription.Metadata.KeepOriginalTitle && ((videoInfo.IsShow && videoInfo.HasSeasonEpisodeNumbering) || (subscription.Series.TreatNonEpisodesAsExtras && videoInfo.SeasonNumber.HasValue)))
        {
            targetPath = Path.Combine(targetPath, $"Staffel {videoInfo.SeasonNumber!.Value}");
        }

        if (subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow)
        {
            if (videoInfo.IsTrailer)
            {
                targetPath = Path.Combine(targetPath, "trailers");
            }
            else if (videoInfo.IsInterview)
            {
                targetPath = Path.Combine(targetPath, "interviews");
            }
            else
            {
                targetPath = Path.Combine(targetPath, "extras");
            }
        }

        if (!subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow)
        {
            var sanitizedTitle = SanitizeDirectoryName(videoInfo.Title);
            targetPath = Path.Combine(targetPath, sanitizedTitle);
        }

        return targetPath;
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

    private FileType GetTargetMainType(VideoInfo videoInfo, Subscription subscription)
    {
        bool useStrm = subscription.Download.UseStreamingUrlFiles || (subscription.Series.SaveExtrasAsStrm && subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow);
        if (useStrm)
        {
            return FileType.Strm;
        }

        // Audiodesc. should alwas be Audioonly, SignLang must be Video because else its nonsense
        // Plain language, like audio description, is a second soundtrack for the same picture.
        if ((videoInfo is { Language: "deu", HasAudiodescription: false, HasClearLanguage: false } or { HasSignLanguage: true }) || subscription.Download.DownloadFullVideoForSecondaryAudio)
        {
            return FileType.Video;
        }

        return FileType.Audio;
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
