using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;

/// <summary>
/// Keeps the times in a small file in the folder of the plugin. It only changes when a broadcaster stops answering or starts again.
/// </summary>
public sealed class OutageLog : IOutageLog
{
    private const string FileName = "outages.json";

    private readonly ILogger<OutageLog> _logger;
    private readonly Lock _lock = new();
    private Dictionary<string, DateTimeOffset>? _starts;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutageLog"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public OutageLog(ILogger<OutageLog> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Gets the folder, null for the one of the plugin. That one is not known yet when this is created.
    /// </summary>
    internal string? Folder { get; init; }

    /// <inheritdoc />
    public DateTimeOffset? GetStart(string broadcaster)
    {
        lock (_lock)
        {
            return Load().TryGetValue(broadcaster, out var start) ? start : null;
        }
    }

    /// <inheritdoc />
    public void SetStart(string broadcaster, DateTimeOffset? start)
    {
        lock (_lock)
        {
            var starts = Load();
            if (start is null ? !starts.Remove(broadcaster) : starts.TryGetValue(broadcaster, out var known) && known == start)
            {
                return;
            }

            if (start is { } time)
            {
                starts[broadcaster] = time;
            }

            try
            {
                if (GetFolder() is { } folder)
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(starts));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Until the next restart, it is known anyway.
                _logger.LogWarning(ex, "Could not note since when {Broadcaster} does not answer.", broadcaster);
            }
        }
    }

    private string? GetFolder() => Folder ?? Plugin.Instance?.DataFolderPath;

    private Dictionary<string, DateTimeOffset> Load()
    {
        if (_starts is not null)
        {
            return _starts;
        }

        try
        {
            if (GetFolder() is { } folder && Path.Combine(folder, FileName) is var path && File.Exists(path))
            {
                _starts = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Could not read since when the broadcasters do not answer.");
        }

        return _starts ??= [];
    }
}
