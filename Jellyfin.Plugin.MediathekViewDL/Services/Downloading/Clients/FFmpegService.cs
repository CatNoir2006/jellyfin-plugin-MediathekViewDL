using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Service for handling ffmpeg operations.
/// </summary>
public class FFmpegService : IFFmpegService
{
    private readonly ILogger<FFmpegService> _logger;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IUrlValidationService _urlValidationService;
    private readonly IConfigurationProvider _configurationProvider;

    private static readonly Regex DurationRegex = new Regex(@"Duration:\s+(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex TimeRegex = new Regex(@"time=(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex BitrateRegex = new Regex(@"bitrate=\s*([\d\.]+\s*\w+/s)", RegexOptions.Compiled);
    private static readonly Regex SpeedRegex = new Regex(@"speed=\s*([\d\.]+x)", RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of the <see cref="FFmpegService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="mediaEncoder">The MediaEncoder.</param>
    /// <param name="urlValidationService">The UrlValidationService.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    public FFmpegService(ILogger<FFmpegService> logger, IMediaEncoder mediaEncoder, IUrlValidationService urlValidationService, IConfigurationProvider configurationProvider)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
        _urlValidationService = urlValidationService;
        _configurationProvider = configurationProvider;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioAsync(string tempVideoPath, string outputAudioPath, string languageCode, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", tempVideoPath, outputAudioPath, languageCode);
        if (string.IsNullOrWhiteSpace(_mediaEncoder.EncoderPath))
        {
            _logger.LogError("FFmpeg encoder path is not configured.");
            return false;
        }

        // Build ffmpeg arguments
        string[] args = ["-i", tempVideoPath, "-vn", "-acodec", "copy", "-metadata:s:a:0", $"language={languageCode}", "-f", "matroska", "-y", outputAudioPath];
        // Execute ffmpeg
        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioFromWebAsync(string videoUrl, string outputAudioPath, string languageCode, bool setOriginalLanguageTag, bool isAudioDescription, string? trackTitle, Metadata.MediaMetadata? metadata, IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(videoUrl, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", videoUrl);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", videoUrl);
            return false;
        }

        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", videoUrl, outputAudioPath, languageCode);

        var args = CreateAudioArguments(videoUrl, outputAudioPath, languageCode, setOriginalLanguageTag, isAudioDescription, trackTitle, metadata);
        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);
        return res.ExitCode == 0 && IsCompleteTransfer(res.Error, videoUrl);
    }

    /// <inheritdoc />
    public async Task<LocalMediaInfo?> GetMediaInfoAsync(string urlOrPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            _logger.LogError("URL or path cannot be null or empty.");
            return null;
        }

        string actualUrlOrPath = urlOrPath;
        if (urlOrPath.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(urlOrPath))
        {
            try
            {
                actualUrlOrPath = (await File.ReadAllTextAsync(urlOrPath, cancellationToken).ConfigureAwait(false)).Trim();
                _logger.LogDebug("Read URL from .strm file: {Url}", actualUrlOrPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to read .strm file at {Path}", urlOrPath);
                return null;
            }
        }

        _logger.LogDebug("Probing media info for '{UrlOrPath}' ", actualUrlOrPath);

        // Security check: If it's not a verified local file path, it must be a valid URL
        if (!File.Exists(actualUrlOrPath))
        {
            try
            {
                if (!await _urlValidationService.ValidateUrlAsync(actualUrlOrPath, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogError("Validation failed for '{Input}' (not a local file and URL validation failed)", actualUrlOrPath);
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Validation threw exception for '{Input}'", actualUrlOrPath);
                return null;
            }
        }

        // Arguments to get stream info in JSON format
        // We remove -select_streams v:0 to support audio-only files
        string[] args =
        [
            "-v", "error",
            "-show_entries", "stream=index,width,height,duration,codec_type,codec_name,channels:stream_disposition=default:format=duration,size",
            "-of", "json",
            actualUrlOrPath
        ];

        var res = await ExecuteFFmpegAsync(args, cancellationToken, true).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogWarning("ffprobe failed for '{UrlOrPath}' with exit code {ExitCode}. Error: {Error}", actualUrlOrPath, res.ExitCode, res.Error);
            return null;
        }

        if (string.IsNullOrWhiteSpace(res.Output))
        {
            _logger.LogWarning("ffprobe returned empty output for '{UrlOrPath}'.", actualUrlOrPath);
            return null;
        }

        var result = JsonSerializer.Deserialize<FfprobeOutput>(res.Output);

        if (result?.Streams == null || result.Streams.Count == 0)
        {
            _logger.LogWarning("No streams found for '{UrlOrPath}' or JSON parsing failed.", actualUrlOrPath);
            return null;
        }

        // Prefer video stream for width/height, but take duration from any stream or format
        var videoStream = result.Streams.FirstOrDefault(s => s.CodecType == "video");
        var firstStream = result.Streams[0];
        var format = result.Format;

        TimeSpan? duration = null;

        // Try to get duration from format first (usually most reliable)
        if (double.TryParse(format?.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var formatDuration))
        {
            duration = TimeSpan.FromSeconds(formatDuration);
        }
        else
        {
            // Fallback to streams
            foreach (var stream in result.Streams)
            {
                if (double.TryParse(stream.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var streamDuration))
                {
                    duration = TimeSpan.FromSeconds(streamDuration);
                    break;
                }
            }
        }

        long? fileSize = null;
        if (long.TryParse(format?.Size, out var formatSize))
        {
            fileSize = formatSize;
        }
        else if (File.Exists(urlOrPath))
        {
            // Fallback for local files if ffprobe doesn't provide size
            try
            {
                fileSize = new FileInfo(urlOrPath).Length;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not get file size for local file '{UrlOrPath}'.", urlOrPath);
            }
        }

        return new LocalMediaInfo
        {
            FilePath = urlOrPath,
            Width = videoStream?.Width,
            Height = videoStream?.Height,
            Duration = duration,
            FileSize = fileSize,
            VideoTracks = result.Streams.Where(stream => stream.CodecType == "video").Select(stream => new VideoTrack(stream.Index, stream.Height, stream.CodecName)).ToList(),
            AudioIndex = result.Streams.Where(stream => stream.CodecType == "audio").OrderByDescending(stream => stream.Disposition?.IsDefault).ThenByDescending(stream => stream.Channels).FirstOrDefault()?.Index,
        };
    }

    /// <inheritdoc />
    public async Task<bool> DownloadFileAsync(string url, string outputPath, int readRate, IProgress<double> progress, CancellationToken cancellationToken, Metadata.MediaMetadata? metadata = null, BaseDownloadSettings? quality = null)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(url, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", url);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", url);
            return false;
        }

        IReadOnlyList<int>? tracks = null;
        if (quality is not null && HlsLiveStreamDetector.IsHlsUrl(url) && VideoTrack.MustBeChosen(quality))
        {
            if (await GetMediaInfoAsync(url, cancellationToken).ConfigureAwait(false) is not { } info)
            {
                _logger.LogError("Could not read the resolutions of '{Url}'", url);
                return false;
            }

            if (info.VideoTracks.Count > 1)
            {
                var chosen = VideoTrack.Choose(info.VideoTracks, quality)!;
                _logger.LogInformation("'{Url}' has several resolutions, the one with a height of {Height} fits the settings", url, chosen.Height);
                tracks = info.AudioIndex is { } audio ? [chosen.Index, audio] : [chosen.Index];
            }
        }

        _logger.LogInformation("Downloading media from '{Url}' to '{Output}'", url, outputPath);

        var args = CreateDownloadArguments(url, outputPath, readRate, metadata, tracks);
        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogError(
                "FFmpeg download failed with exit code {ExitCode}. Error output (last 2000 chars): {Error}",
                res.ExitCode,
                res.Error?.Length > 2000 ? res.Error[^2000..] : res.Error);
            return false;
        }

        return IsCompleteTransfer(res.Error, url);
    }

    /// <summary>
    /// Creates the arguments to save a video from the web.
    /// </summary>
    /// <remarks>
    /// ffmpeg 8.1 takes over the subtitles of a playlist, too, and then reports the time of the track that is furthest behind.
    /// A complete video whose last subtitle is a minute before the end looked as if it had broken off there, see
    /// <see cref="FFmpegTransfer.FindShortfall"/>. If the user wants subtitles, the plugin loads them as a file of their own.
    /// </remarks>
    /// <param name="url">The source.</param>
    /// <param name="outputPath">The file to write.</param>
    /// <param name="readRate">The speed limit as a multiple of the playback speed, 0 for none.</param>
    /// <param name="metadata">The metadata to embed, or null for none.</param>
    /// <param name="tracks">The tracks to take, or null for those ffmpeg takes by itself: the best video and the default sound.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> CreateDownloadArguments(string url, string outputPath, int readRate, Metadata.MediaMetadata? metadata, IReadOnlyList<int>? tracks = null)
    {
        var args = new List<string>();

        // M3U8/HLS streams need protocol whitelist
        if (HlsLiveStreamDetector.IsHlsUrl(url))
        {
            args.Add("-protocol_whitelist");
            args.Add("file,http,https,tcp,tls");
        }

        if (readRate > 0)
        {
            args.Add("-readrate");
            args.Add(readRate.ToString(CultureInfo.InvariantCulture));
        }

        args.AddRange(FFmpegTransfer.ReconnectArguments(url));
        args.Add("-i");
        args.Add(url);
        foreach (var track in tracks ?? [])
        {
            args.Add("-map");
            args.Add($"0:{track.ToString(CultureInfo.InvariantCulture)}");
        }

        AddMetadata(args, metadata);

        // Some broadcasters call their German sound English, and that is what Jellyfin would show.
        if (metadata?.Language is { Length: > 0 } language and not "und")
        {
            args.Add("-metadata:s:a:0");
            args.Add($"language={language}");
        }

        // The sound in the video is the one to start with. Some streams (SRF) do not mark it, and between
        // unmarked tracks Jellyfin prefers a file of its own, even the audio description.
        // "+" keeps the other marks; a video without sound is no error.
        args.Add("-disposition:a:0");
        args.Add("+default");

        args.Add("-sn");
        args.Add("-c");
        args.Add("copy");
        args.Add("-f");
        args.Add("matroska");
        args.Add("-y");
        args.Add(outputPath);
        return args;
    }

    /// <summary>
    /// Creates the arguments to save only the sound of a video from the web. Without subtitles, see <see cref="CreateDownloadArguments"/>.
    /// </summary>
    /// <param name="videoUrl">The source.</param>
    /// <param name="outputAudioPath">The file to write.</param>
    /// <param name="languageCode">The language of the sound track.</param>
    /// <param name="setOriginalLanguageTag">Whether to mark it as the original.</param>
    /// <param name="isAudioDescription">Whether to mark it as an audio description.</param>
    /// <param name="trackTitle">The title of the sound track, or null for none.</param>
    /// <param name="metadata">The metadata to embed, or null for none.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> CreateAudioArguments(string videoUrl, string outputAudioPath, string languageCode, bool setOriginalLanguageTag, bool isAudioDescription, string? trackTitle, Metadata.MediaMetadata? metadata)
    {
        var args = new List<string>(FFmpegTransfer.ReconnectArguments(videoUrl))
        {
            "-i",
            videoUrl,
            "-vn",
            "-sn",
            "-acodec",
            "copy",
            "-metadata:s:a:0",
            $"language={languageCode}"
        };

        AddMetadata(args, metadata);
        if (!string.IsNullOrWhiteSpace(trackTitle))
        {
            args.Add("-metadata:s:a:0");
            args.Add($"title={trackTitle}");
        }

        var dispositions = new List<string>();

        if (setOriginalLanguageTag)
        {
            dispositions.Add("original");
        }

        if (isAudioDescription)
        {
            dispositions.Add("visual_impaired");
        }

        // Always set, otherwise ffmpeg takes over "default" from the source, and this is never the sound to start with.
        // Jellyfin only looks for that in the file name, other players look at the track.
        args.Add("-disposition:a:0");
        args.Add(dispositions.Count > 0 ? string.Join("+", dispositions) : "0");

        args.Add("-f");
        args.Add("matroska");
        args.Add("-y"); // Force overwrite Temp Path.
        args.Add(outputAudioPath);
        return args;
    }

    private static void AddMetadata(List<string> args, Metadata.MediaMetadata? metadata)
    {
        if (metadata is not null)
        {
            args.Add("-metadata");
            args.Add($"{MediaMetadataKeys.MetadataKey}={MediaMetadataKeys.Serialize(metadata)}");
        }
    }

    /// <summary>
    /// Checks that ffmpeg got the whole source: it exits with code 0 even when the connection broke
    /// off midway, see <see cref="FFmpegTransfer"/>.
    /// </summary>
    private bool IsCompleteTransfer(string? ffmpegOutput, string url)
    {
        if (FFmpegTransfer.FindShortfall(ffmpegOutput) is not (TimeSpan expected, TimeSpan reached))
        {
            return true;
        }

        _logger.LogWarning(
            "The transfer from '{Url}' broke off at {Reached} of {Expected}; discarding the incomplete file. The next run tries again.",
            url,
            reached,
            expected);
        return false;
    }

    /// <inheritdoc />
    public async Task<(int ExitCode, string Output, string Error)> ExecuteFFmpegAsync(IEnumerable<string> args, CancellationToken cancellationToken, bool useProbe = false, IProgress<double>? progress = null)
    {
        string? executablePath = useProbe ? _mediaEncoder.ProbePath : _mediaEncoder.EncoderPath;
        string toolName = useProbe ? "FFprobe" : "FFmpeg";

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _logger.LogError("{ToolName} path is not configured.", toolName);
            return (-1, string.Empty, $"{toolName} path is not configured.");
        }

        var startInfo = CreateStartInfo(executablePath, FFmpegTransfer.WithWebInputOptions(args, useProbe, UserAgentHandler.GetUserAgent(_configurationProvider)));

        using var process = new Process();
        process.StartInfo = startInfo;

        var onExitHandler = GetProcessExitHandler(process);

        try
        {
            process.Start();

            AppDomain.CurrentDomain.ProcessExit += onExitHandler;

            using var registration = cancellationToken.Register(() =>
            {
                KillProcess(process);
            });

            if (progress != null)
            {
                var outputBuilder = new StringBuilder();
                var errorBuilder = new StringBuilder();
                TimeSpan totalDuration = TimeSpan.Zero;

                process.OutputDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        outputBuilder.AppendLine(e.Data);
                    }
                };

                process.ErrorDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        errorBuilder.AppendLine(e.Data);
                        var parseResult = ParseLine(e.Data);
                        ParseProgress(parseResult, progress, ref totalDuration);
                    }
                };

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                return (process.ExitCode, outputBuilder.ToString(), errorBuilder.ToString());
            }
            else
            {
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);

                return (process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("{ToolName} execution cancelled.", toolName);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing {ToolName}.", toolName);
            return (-1, string.Empty, ex.Message);
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= onExitHandler;
            KillProcess(process);
        }
    }

    /// <summary>
    /// Creates the start information for ffmpeg or ffprobe.
    /// </summary>
    /// <param name="executablePath">The program.</param>
    /// <param name="args">Its arguments.</param>
    /// <returns>The start information.</returns>
    internal static ProcessStartInfo CreateStartInfo(string executablePath, IEnumerable<string> args)
    {
        return new ProcessStartInfo(executablePath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,

            // Both always write UTF-8. Without this, Windows reads it in the code page of the console: "T├Âdlich".
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    private void ParseProgress(ParseResult parseResult, IProgress<double> progress, ref TimeSpan totalDuration)
    {
        // Check for duration
        if (totalDuration == TimeSpan.Zero)
        {
            totalDuration = parseResult.TotalDuration;
        }

        // Check for time
        if (totalDuration != TimeSpan.Zero && parseResult.CurrentTime != TimeSpan.Zero)
        {
            var percentage = (parseResult.CurrentTime.TotalSeconds / totalDuration.TotalSeconds) * 100;
            if (percentage > 100)
            {
                percentage = 100;
            }

            progress.Report(percentage);
        }
    }

    private ParseResult ParseLine(string line)
    {
        var parseResult = new ParseResult();

        // Parse Total Duration
        var matchTotal = DurationRegex.Match(line);
        if (matchTotal.Success)
        {
            if (TimeSpan.TryParse(matchTotal.Groups[1].Value, CultureInfo.InvariantCulture, out var duration))
            {
                parseResult.TotalDuration = duration;
            }
        }

        // Parse Current Time
        var matchTime = TimeRegex.Match(line);
        if (matchTime.Success)
        {
            if (TimeSpan.TryParse(matchTime.Groups[1].Value, CultureInfo.InvariantCulture, out var currentTime))
            {
                parseResult.CurrentTime = currentTime;
            }
        }

        // Parse Bitrate
        var matchBitrate = BitrateRegex.Match(line);
        if (matchBitrate.Success)
        {
            parseResult.Bitrate = matchBitrate.Groups[1].Value;
        }

        // Parse Speed
        var matchSpeed = SpeedRegex.Match(line);
        if (matchSpeed.Success)
        {
            parseResult.CurrentSpeed = matchSpeed.Groups[1].Value;
        }

        return parseResult;
    }

    private EventHandler GetProcessExitHandler(Process process)
    {
        return (sender, e) =>
        {
            KillProcess(process);
        };
    }

    private void KillProcess(Process process)
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to kill ffmpeg process.");
        }
    }

    // Helper classes for JSON deserialization of ffprobe output
    private sealed record FfprobeOutput
    {
        [JsonPropertyName("streams")]
        public List<FfprobeStream>? Streams { get; init; } // Verwenden Sie 'init' für Unveränderlichkeit

        [JsonPropertyName("format")]
        public FfprobeFormat? Format { get; init; }
    }

    private sealed record FfprobeStream
    {
        [JsonPropertyName("index")]
        public int Index { get; init; }

        [JsonPropertyName("codec_name")]
        public string? CodecName { get; init; }

        [JsonPropertyName("channels")]
        public int? Channels { get; init; }

        [JsonPropertyName("disposition")]
        public FfprobeDisposition? Disposition { get; init; }

        [JsonPropertyName("width")]
        public int? Width { get; init; }

        [JsonPropertyName("height")]
        public int? Height { get; init; }

        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // ffprobe outputs duration as string "HH:MM:SS.MICROSECONDS"

        [JsonPropertyName("codec_type")]
        public string? CodecType { get; init; }
    }

    private sealed record FfprobeDisposition
    {
        [JsonPropertyName("default")]
        public int IsDefault { get; init; }
    }

    private sealed record FfprobeFormat
    {
        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // Can also be in format section

        [JsonPropertyName("size")]
        public string? Size { get; init; } // Size as string
    }

    private sealed record ParseResult
    {
        public TimeSpan TotalDuration { get; set; }

        public TimeSpan CurrentTime { get; set; }

        public string? CurrentSpeed { get; set; }

        public string? Bitrate { get; set; }
    }
}
