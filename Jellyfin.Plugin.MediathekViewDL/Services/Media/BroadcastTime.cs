using System;
using System.Globalization;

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

    /// <summary>
    /// Gets the German date of a broadcast, the way it is added to a title. Just after midnight, UTC has another one.
    /// </summary>
    /// <param name="airTime">The broadcast time.</param>
    /// <returns>The date, "2026-12-08".</returns>
    public static string ToGermanDate(DateTimeOffset airTime) => ToGermanTime(airTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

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
