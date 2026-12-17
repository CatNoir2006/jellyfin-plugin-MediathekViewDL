using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class BroadcastWeekdayTests
{
    private static readonly DayOfWeek[] _workdays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    [Theory]
    [InlineData("2026-12-04T14:05:00Z", true)] // Friday afternoon
    [InlineData("2026-12-05T14:05:00Z", false)] // Saturday
    [InlineData("2026-12-06T22:30:00Z", false)] // Sunday 23:30 in Germany
    [InlineData("2026-12-06T23:30:00Z", true)] // already Monday 00:30 in Germany
    [InlineData("2026-12-04T23:30:00Z", false)] // already Saturday 00:30 in Germany
    public void IsOnSelectedWeekday_ShouldUseTheGermanLocalDay(string utc, bool expected)
    {
        // Arrange
        var item = CreateItem(utc);

        // Act
        var result = SubscriptionProcessor.IsOnSelectedWeekday(item, _workdays);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsOnSelectedWeekday_ShouldLetEveryDayPass_WhenNoneIsSelected()
    {
        // Arrange
        var item = CreateItem("2026-12-05T14:05:00Z"); // Saturday

        // Act
        var result = SubscriptionProcessor.IsOnSelectedWeekday(item, []);

        // Assert
        Assert.True(result);
    }

    private static ResultItemDto CreateItem(string utc) => new()
    {
        Id = "id",
        Title = "Folge",
        Topic = "Bares für Rares",
        Channel = "ZDF",
        Description = string.Empty,
        Timestamp = DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture),
        VideoUrls = new List<VideoUrlDto>(),
        SubtitleUrls = new List<SubtitleUrlDto>(),
        ExternalIds = new List<ExternalId>()
    };
}
