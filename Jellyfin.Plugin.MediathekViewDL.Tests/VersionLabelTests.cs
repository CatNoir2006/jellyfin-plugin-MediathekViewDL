using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class VersionLabelTests
{
    [Theory]
    [InlineData("deu", false, false, false, "Beforeigners")]
    [InlineData("fra", false, false, false, "Beforeigners (Französisch)")]
    [InlineData("nor", false, false, false, "Beforeigners (Norwegisch)")]
    [InlineData("und", false, false, false, "Beforeigners (Originalversion)")]
    [InlineData("xyz", false, false, false, "Beforeigners (xyz)")]
    [InlineData("deu", true, false, false, "Beforeigners (Audiodeskription)")]
    [InlineData("fra", true, false, false, "Beforeigners (Französisch, Audiodeskription)")]
    [InlineData("deu", false, true, false, "Beforeigners (Klare Sprache)")]
    [InlineData("deu", false, false, true, "Beforeigners (Gebärdensprache)")]
    public void AddTo_ShouldTellTheVersionsApart(string language, bool audioDescription, bool clearLanguage, bool signLanguage, string expected)
    {
        // Arrange
        var videoInfo = new VideoInfo { Title = "Beforeigners", Language = language, HasAudiodescription = audioDescription, HasClearLanguage = clearLanguage, HasSignLanguage = signLanguage };
        var plan = DownloadPlanner.CreatePlan(videoInfo, PlanSettings.Default("Beforeigners"));
        var culture = CultureInfo.CurrentUICulture;

        // Act
        var label = VersionLabel.AddTo(plan);

        // Assert
        Assert.Equal(expected, label);
        Assert.Equal(culture, CultureInfo.CurrentUICulture);
    }

    [Theory]
    [InlineData("deu", false, false, "Deutsch")]
    [InlineData("fra", true, false, "Französisch, Audiodeskription")]
    [InlineData("deu", false, true, "Deutsch, Gebärdensprache")]
    public void Get_ShouldNameTheVersion(string language, bool audioDescription, bool signLanguage, string expected)
    {
        // Arrange
        var plan = DownloadPlanner.CreatePlan(new VideoInfo { Title = "Tatort (Audiodeskription)", Language = language, HasAudiodescription = audioDescription, HasSignLanguage = signLanguage }, PlanSettings.Default("Tatort"));

        // Act
        var label = VersionLabel.Get(plan);

        // Assert
        Assert.Equal(expected, label);
    }

    [Theory]
    [InlineData("Nieto (Englisch)", "eng", false, "Nieto (Englisch)")]
    [InlineData("Tatort (Audiodeskription)", "deu", true, "Tatort (Audiodeskription)")]
    [InlineData("Tatort (Audiodeskription)", "fra", true, "Tatort (Audiodeskription) (Französisch)")]
    [InlineData("Englisch für Anfänger", "eng", false, "Englisch für Anfänger (Englisch)")]
    public void AddTo_ShouldNotRepeatWhatTheTitleSays(string title, string language, bool audioDescription, string expected)
    {
        // Arrange: a subscription can keep the original title
        var plan = DownloadPlanner.CreatePlan(new VideoInfo { Title = title, Language = language, HasAudiodescription = audioDescription }, PlanSettings.Default("Tatort"));

        // Act
        var label = VersionLabel.AddTo(plan);

        // Assert
        Assert.Equal(expected, label);
    }
}
