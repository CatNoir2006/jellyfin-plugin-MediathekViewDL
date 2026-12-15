using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class BroadcastTimeTests
{
    [Theory]
    [InlineData(2024, 7, 5, 18, 15, "2024-07-05 20:15")] // summer time, UTC+2
    [InlineData(2024, 1, 15, 19, 15, "2024-01-15 20:15")] // winter time, UTC+1
    [InlineData(2024, 1, 15, 23, 30, "2024-01-16 00:30")] // after midnight in Germany: the next day
    public void ToGermanTime_ShouldConvertFromUtc(int year, int month, int day, int hour, int minute, string expected)
    {
        // Arrange
        var utc = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);

        // Act
        var german = BroadcastTime.ToGermanTime(utc);

        // Assert
        Assert.Equal(expected, german.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }
}
