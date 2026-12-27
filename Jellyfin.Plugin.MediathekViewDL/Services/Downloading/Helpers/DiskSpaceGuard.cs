using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <inheritdoc />
/// <remarks>
/// Has to be a single instance: when several downloads run out of space together, only one of them is stopped at first.
/// </remarks>
public class DiskSpaceGuard : IDiskSpaceGuard
{
    private static readonly CultureInfo _german = CultureInfo.GetCultureInfo("de-DE");

    private readonly IConfigurationProvider _configurationProvider;
    private readonly IServerApplicationPaths _applicationPaths;
    private readonly ILogger<DiskSpaceGuard> _logger;
    private readonly object _stopLock = new();
    private long _lastStop = long.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskSpaceGuard"/> class.
    /// </summary>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="applicationPaths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    public DiskSpaceGuard(IConfigurationProvider configurationProvider, IServerApplicationPaths applicationPaths, ILogger<DiskSpaceGuard> logger)
    {
        _configurationProvider = configurationProvider;
        _applicationPaths = applicationPaths;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets the time between two checks during a download.
    /// </summary>
    internal TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets how long the others wait after one download was stopped. By then its file is deleted, and
    /// there may be enough space for them again. Nobody waits once less than half of the reserve is left.
    /// </summary>
    internal TimeSpan TimeToRecover { get; set; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public string? FindShortage(DownloadItem item, long? size)
    {
        ArgumentNullException.ThrowIfNull(item);
        var directories = GetDirectories(item);
        if (_configurationProvider.ConfigurationOrNull?.Maintenance.AllowDownloadOnUnknownDiskSpace != true
            && Array.Find(directories, directory => GetFreeSpace(directory) is null) is { } unknown)
        {
            return DescribeUnknownSpace(unknown);
        }

        return FindShortage(directories, size)?.Reason;
    }

    /// <inheritdoc />
    public DiskSpaceWatch Watch(DownloadItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);

        var directories = GetDirectories(item);
        return new DiskSpaceWatch(
            () =>
            {
                try
                {
                    return FindShortageToStopFor(item, directories);
                }
                catch (Exception ex)
                {
                    // An exception in a timer would end the whole server.
                    _logger.LogWarning(ex, "Could not check the free disk space for '{Path}'.", item.DestinationPath);
                    return null;
                }
            },
            CheckInterval,
            cancellationToken);
    }

    /// <summary>
    /// Tells the user why nothing is saved to a drive whose free space is unknown.
    /// </summary>
    /// <param name="directory">The folder.</param>
    /// <returns>The reason.</returns>
    internal static string DescribeUnknownSpace(string? directory) =>
        $"Der freie Speicherplatz in '{directory}' lässt sich nicht ermitteln. Unter „Einstellungen“, „Wartung“ lassen sich Downloads für diesen Fall erlauben.";

    /// <summary>
    /// Gets the free disk space.
    /// </summary>
    /// <param name="directory">The folder.</param>
    /// <returns>The free space in bytes, or null if it is unknown.</returns>
    protected virtual long? GetFreeSpace(string directory) => FileDownloader.GetDiskSpace(directory);

    private static string Format(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", _german) + " GB";

    // The file is written to the temporary folder first, which can be on another drive.
    private string[] GetDirectories(DownloadItem item)
    {
        var temporaryFile = TempFileHelper.GetTempFilePath(item.DestinationPath, null, _configurationProvider, _applicationPaths, _logger);
        return new[] { Path.GetDirectoryName(temporaryFile), Path.GetDirectoryName(item.DestinationPath) }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    // Of two drives, the fuller one counts.
    private Shortage? FindShortage(string[] directories, long? size)
    {
        var reserve = _configurationProvider.ConfigurationOrNull?.Download.MinFreeDiskSpaceBytes ?? 0;
        Shortage? shortage = null;
        foreach (var directory in directories)
        {
            var free = GetFreeSpace(directory);
            if (free is null)
            {
                _logger.LogDebug("The free disk space of '{Directory}' is unknown, going on without a check.", directory);
            }
            else if (free < reserve + (size ?? 0) && (shortage is null || free < shortage.Free))
            {
                var needed = size is null ? string.Empty : $"{Format(size.Value)} für das Video und ";
                var reason = $"Nicht genügend freier Speicherplatz in '{directory}': {Format(free.Value)} frei, benötigt werden {needed}{Format(reserve)} Reserve.";
                shortage = new Shortage(reason, free.Value, IsSevere: free < reserve / 2);
            }
        }

        return shortage;
    }

    private string? FindShortageToStopFor(DownloadItem item, string[] directories)
    {
        if (FindShortage(directories, null) is not { } shortage)
        {
            return null;
        }

        lock (_stopLock)
        {
            // With less than half of the reserve left, the disk could be full before the others get their turn.
            var now = Environment.TickCount64;
            if (!shortage.IsSevere && _lastStop != long.MinValue && now - _lastStop < TimeToRecover.TotalMilliseconds)
            {
                return null;
            }

            _lastStop = now;
        }

        _logger.LogWarning("Stopping the download of '{Path}': {Reason}", item.DestinationPath, shortage.Reason);
        return shortage.Reason;
    }

    private sealed record Shortage(string Reason, long Free, bool IsSevere);
}
