using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class VersionPreferenceTests
{
    [Theory]
    [InlineData("fra 2", "und 3", "")] // dubbed before an original in an unknown language, even with a worse picture
    [InlineData("und 2", "fra 3", "und,fra")] // unless the list says otherwise
    [InlineData("und deu 2", "fra 3", "")] // subtitles one can read count more
    [InlineData("fra 3", "fra 2", "")]
    public void Rate_ShouldPreferTheFirstVersion(string better, string worse, string languages)
    {
        // Arrange
        var settings = new DownloadSettings();
        foreach (var language in languages.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            settings.SelectedAudioLanguages.Add(language);
        }

        // Act
        var ratings = (VersionPreference.Rate(Create(better), settings), VersionPreference.Rate(Create(worse), settings));

        // Assert
        Assert.True(ratings.Item1.CompareTo(ratings.Item2) < 0, ratings.ToString());
    }

    // "language [subtitles] quality"
    private static PlannedVersion Create(string version)
    {
        var parts = version.Split(' ');
        var info = new VideoInfo { Title = "Nieto", Language = parts[0], IsOriginal = parts[0] == "und", SubtitleLanguage = parts.Length > 2 ? parts[1] : null };
        var entry = new ResultItemDto
        {
            Id = "1",
            Channel = "ARTE.FR",
            Topic = "Nieto",
            Title = "Nieto",
            Description = string.Empty,
            VideoUrls = [new VideoUrlDto { Url = "https://example.org/a.m3u8", Quality = int.Parse(parts[^1], System.Globalization.CultureInfo.InvariantCulture) }],
            SubtitleUrls = [],
            ExternalIds = [],
        };
        return new PlannedVersion(entry, DownloadPlanner.CreatePlan(info, PlanSettings.Default("Nieto")));
    }
}
