using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Default implementation of <see cref="IEmbeddedMetadataReader"/>.
/// .strm files are read directly, matroska files are read with ffprobe.
/// </summary>
public class EmbeddedMetadataReader : IEmbeddedMetadataReader
{
    private static readonly string[] _matroskaExtensions = [".mkv", ".mka"];

    private readonly IFFmpegService _ffmpegService;
    private readonly ILogger<EmbeddedMetadataReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedMetadataReader"/> class.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service (used for ffprobe).</param>
    /// <param name="logger">The logger.</param>
    public EmbeddedMetadataReader(IFFmpegService ffmpegService, ILogger<EmbeddedMetadataReader> logger)
    {
        _ffmpegService = ffmpegService;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets how long reading one file may take.
    /// </summary>
    internal TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public async Task<MediaMetadata?> ReadAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var extension = Path.GetExtension(path);
        try
        {
            if (string.Equals(extension, ".strm", StringComparison.OrdinalIgnoreCase))
            {
                return await ReadFromStrmAsync(path, cancellationToken).ConfigureAwait(false);
            }

            if (_matroskaExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return await ReadFromMatroskaAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read embedded MediathekViewDL metadata from {Path}", path);
        }

        return null;
    }

    private static async Task<MediaMetadata?> ReadFromStrmAsync(string path, CancellationToken cancellationToken)
    {
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken).ConfigureAwait(false))
        {
            if (line.StartsWith(MediaMetadataKeys.StrmCommentPrefix, StringComparison.Ordinal))
            {
                return MediaMetadataKeys.TryDeserialize(line[MediaMetadataKeys.StrmCommentPrefix.Length..]);
            }
        }

        return null;
    }

    private async Task<MediaMetadata?> ReadFromMatroskaAsync(string path, CancellationToken cancellationToken)
    {
        string[] args = ["-v", "error", "-show_entries", "format_tags", "-of", "json", path];

        // The metadata search reads every file first, so a stalled network drive must not hold it up for ever.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var result = await _ffmpegService.ExecuteFFmpegAsync(args, timeout.Token, true).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger.LogDebug("ffprobe failed for {Path} with exit code {ExitCode}: {Error}", path, result.ExitCode, result.Error);
            return null;
        }

        return ParseFfprobeTags(result.Output);
    }

    /// <summary>
    /// Extracts the embedded metadata from the JSON output of <c>ffprobe -show_entries format_tags -of json</c>.
    /// The matroska demuxer reports tag names in upper case, so the key is matched case-insensitively.
    /// </summary>
    /// <param name="ffprobeJson">The ffprobe output.</param>
    /// <returns>The metadata, or <c>null</c> if the tag is missing or invalid.</returns>
    internal static MediaMetadata? ParseFfprobeTags(string? ffprobeJson)
    {
        if (string.IsNullOrWhiteSpace(ffprobeJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(ffprobeJson);
            if (!doc.RootElement.TryGetProperty("format", out var format)
                || !format.TryGetProperty("tags", out var tags)
                || tags.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var tag in tags.EnumerateObject())
            {
                if (string.Equals(tag.Name, MediaMetadataKeys.MetadataKey, StringComparison.OrdinalIgnoreCase)
                    && tag.Value.ValueKind == JsonValueKind.String)
                {
                    return MediaMetadataKeys.TryDeserialize(tag.Value.GetString());
                }
            }
        }
        catch (JsonException)
        {
            // Invalid ffprobe output: treat as "no metadata".
        }

        return null;
    }
}
