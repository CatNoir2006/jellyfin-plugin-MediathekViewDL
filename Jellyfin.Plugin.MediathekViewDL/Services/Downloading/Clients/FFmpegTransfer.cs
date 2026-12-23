using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Guards ffmpeg transfers from the web against connections that break off midway.
/// </summary>
/// <remarks>
/// When the connection to an HTTP source drops, ffmpeg logs "Error during demuxing: Input/output
/// error", finishes the file with what it got - and still exits with code 0. A two-hour film came
/// out 49 minutes long and would have been stored as complete, another one without a single picture.
/// </remarks>
internal static class FFmpegTransfer
{
    /// <summary>Share of the source length that may be missing on long sources.</summary>
    internal const double RelativeTolerance = 0.01;

    /// <summary>Shortfall that is always tolerated (container vs. stream lengths, last packet).</summary>
    internal static readonly TimeSpan MinimumTolerance = TimeSpan.FromSeconds(10);

    private static readonly Regex DurationRegex = new(@"Duration:\s+(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);

    // "time=00:49:12.34", or "time=N/A" and "time=-00:00:00.02" as long as nothing has arrived
    private static readonly Regex TimeRegex = new(@"\btime=(?:(?<time>\d{2}:\d{2}:\d{2}\.\d+)|-|N/A)", RegexOptions.Compiled);

    /// <summary>How long a network read may wait for data before ffmpeg gives up on it (microseconds).</summary>
    internal const string ReadTimeoutMicroseconds = "30000000";

    /// <summary>
    /// Adds the user agent and a read timeout in front of every HTTP(S) input.
    /// </summary>
    /// <remarks>
    /// Some servers refuse the name ffmpeg gives itself. Without a timeout, ffmpeg and ffprobe wait for
    /// a connection that stalls (stays open, sends nothing) for ever - not even a SIGTERM ends them -
    /// and the download, the subscription run or the queue slot hangs until Jellyfin restarts. With
    /// it, a stalled read fails after 30 s; downloads with <see cref="ReconnectArguments"/> then
    /// resume where they stopped, everything else fails and is tried again later.
    /// </remarks>
    /// <param name="args">The ffmpeg or ffprobe arguments.</param>
    /// <param name="probe">Whether these are ffprobe arguments (input given without "-i").</param>
    /// <param name="userAgent">The user agent.</param>
    /// <returns>The arguments with the options added, except those that are set already.</returns>
    internal static IReadOnlyList<string> WithWebInputOptions(IEnumerable<string> args, bool probe, string userAgent)
    {
        var list = args.ToList();
        string[] options =
        [
            .. list.Contains("-rw_timeout") ? Array.Empty<string>() : ["-rw_timeout", ReadTimeoutMicroseconds],
            .. list.Contains("-user_agent") ? Array.Empty<string>() : ["-user_agent", userAgent]
        ];

        var result = new List<string>(list.Count + (2 * options.Length));
        for (var i = 0; i < list.Count; i++)
        {
            var isInputFlag = list[i] == "-i" && i + 1 < list.Count && IsHttp(list[i + 1]);
            var isBareProbeInput = probe && IsHttp(list[i]) && (i == 0 || list[i - 1] != "-i");
            if (isInputFlag || isBareProbeInput)
            {
                result.AddRange(options);
            }

            result.Add(list[i]);
        }

        return result;
    }

    /// <summary>
    /// Input options that make ffmpeg resume an HTTP(S) source where it left off (a Range request)
    /// when the connection breaks, instead of ending the file there.
    /// </summary>
    /// <param name="url">The source.</param>
    /// <returns>The options to put before <c>-i</c>; empty for anything but HTTP(S).</returns>
    internal static IReadOnlyList<string> ReconnectArguments(string url)
    {
        if (!IsHttp(url))
        {
            return [];
        }

        // Only for sources with a known size (the broadcasters' MP4 files and HLS segments):
        // -reconnect_streamed is left off on purpose, it would restart a chunked stream from
        // the beginning and duplicate what was already written.
        // -reconnect_on_network_error: a read that timed out (see WithWebInputOptions) is resumed too.
        return ["-reconnect", "1", "-reconnect_on_network_error", "1", "-reconnect_delay_max", "30"];
    }

    /// <summary>
    /// Compares the length of the source (ffmpeg's "Duration:") with how far the transfer got (the
    /// last "time=") in ffmpeg's error output.
    /// </summary>
    /// <param name="ffmpegOutput">ffmpeg's error output.</param>
    /// <returns>Source length and reached time if the transfer ended early; null if it is complete or cannot be judged.</returns>
    internal static (TimeSpan Expected, TimeSpan Reached)? FindShortfall(string? ffmpegOutput)
    {
        if (string.IsNullOrEmpty(ffmpegOutput))
        {
            return null;
        }

        var durationMatch = DurationRegex.Match(ffmpegOutput);
        if (!durationMatch.Success
            || !TimeSpan.TryParse(durationMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var expected)
            || expected <= TimeSpan.Zero)
        {
            // Live sources and some playlists report no length ("Duration: N/A").
            return null;
        }

        if (TimeRegex.Matches(ffmpegOutput).LastOrDefault() is not { } last)
        {
            return null;
        }

        // When the connection breaks off right after the header, the file has no picture and no sound. That is
        // never complete, not even for a source shorter than the tolerance.
        var time = last.Groups["time"];
        var reached = TimeSpan.Zero;
        if (time.Success && !TimeSpan.TryParse(time.Value, CultureInfo.InvariantCulture, out reached))
        {
            return null;
        }

        var tolerance = TimeSpan.FromTicks(Math.Max(MinimumTolerance.Ticks, (long)(expected.Ticks * RelativeTolerance)));
        return reached == TimeSpan.Zero || expected - reached > tolerance ? (expected, reached) : null;
    }

    private static bool IsHttp(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
