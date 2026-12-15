using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Guards ffmpeg transfers from the web against connections that break off midway.
/// </summary>
/// <remarks>
/// When the connection to an HTTP source drops, ffmpeg logs "Error during demuxing: Input/output
/// error", finishes the file with what it got - and still exits with code 0. A two-hour film came
/// out 49 minutes long and would have been stored as complete.
/// </remarks>
internal static class FFmpegTransfer
{
    /// <summary>Share of the source length that may be missing on long sources.</summary>
    internal const double RelativeTolerance = 0.01;

    /// <summary>Shortfall that is always tolerated (container vs. stream lengths, last packet).</summary>
    internal static readonly TimeSpan MinimumTolerance = TimeSpan.FromSeconds(10);

    private static readonly Regex DurationRegex = new(@"Duration:\s+(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex TimeRegex = new(@"time=(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Input options that make ffmpeg resume an HTTP(S) source where it left off (a Range request)
    /// when the connection breaks, instead of ending the file there.
    /// </summary>
    /// <param name="url">The source.</param>
    /// <returns>The options to put before <c>-i</c>; empty for anything but HTTP(S).</returns>
    internal static IReadOnlyList<string> ReconnectArguments(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        // Only for sources with a known size (the broadcasters' MP4 files and HLS segments):
        // -reconnect_streamed is left off on purpose, it would restart a chunked stream from
        // the beginning and duplicate what was already written.
        return ["-reconnect", "1", "-reconnect_delay_max", "30"];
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

        TimeSpan? reached = null;
        foreach (Match match in TimeRegex.Matches(ffmpegOutput))
        {
            if (TimeSpan.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var time))
            {
                reached = time;
            }
        }

        if (reached is not TimeSpan last)
        {
            return null;
        }

        var tolerance = TimeSpan.FromTicks(Math.Max(MinimumTolerance.Ticks, (long)(expected.Ticks * RelativeTolerance)));
        return expected - last > tolerance ? (expected, last) : null;
    }
}
