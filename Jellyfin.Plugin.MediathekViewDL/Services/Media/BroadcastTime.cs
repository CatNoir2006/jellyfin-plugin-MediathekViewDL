using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Converts broadcast times to German local time: MediathekView's timestamps are UTC.
/// </summary>
public static class BroadcastTime
{
    private static readonly TimeZoneInfo _germanTime = FindGermanTimeZone();

    /// <summary>
    /// Converts a broadcast time to German local time (CET/CEST).
    /// </summary>
    /// <param name="airTime">The broadcast time.</param>
    /// <returns>The German local time.</returns>
    public static DateTime ToGermanTime(DateTimeOffset airTime)
    {
        return TimeZoneInfo.ConvertTime(airTime, _germanTime).DateTime;
    }

    private static TimeZoneInfo FindGermanTimeZone()
    {
        // IANA id on Linux/macOS, Windows id on Windows.
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // try the next name
            }
        }

        return TimeZoneInfo.Utc;
    }
}
