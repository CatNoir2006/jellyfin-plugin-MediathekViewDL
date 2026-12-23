using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class TitleCleanupTests
{
    [Theory]
    [InlineData("\"Er wurde sehr geliebt!\" - Die Trödel-Show mit Horst Lichter", "\"Er wurde sehr geliebt!\"")]
    [InlineData("Taschenuhr | Die Trödel-Show mit Horst Lichter", "Taschenuhr")]
    [InlineData("Die Trödel-Show mit Horst Lichter: Taschenuhr", "Taschenuhr")]
    [InlineData("Taschenuhr - die trödel-show mit horst lichter", "Taschenuhr")]
    [InlineData("Taschenuhr - Die Trödel-Show mit Horst Lichter - Spezial", "Taschenuhr - Spezial")]
    [InlineData("Taschenuhr", "Taschenuhr")]
    public void RemoveParts_ShouldRemoveConfiguredTextWithSeparator(string title, string expected)
    {
        // Arrange
        const string Configured = "Die Trödel-Show mit Horst Lichter";

        // Act
        var result = TitleCleanup.RemoveParts(title, Configured);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void RemoveParts_ShouldRemoveEveryConfiguredLine()
    {
        // Arrange
        const string Configured = "Die Trödel-Show mit Horst Lichter\r\n\r\n  Spezial  \n";

        // Act
        var result = TitleCleanup.RemoveParts("Taschenuhr - Die Trödel-Show mit Horst Lichter - Spezial", Configured);

        // Assert
        Assert.Equal("Taschenuhr", result);
    }

    [Fact]
    public void RemoveParts_ShouldOnlyRemoveWholeWords()
    {
        // Arrange / Act
        var result = TitleCleanup.RemoveParts("Showtanz im Händlerraum - Show", "Show");

        // Assert
        Assert.Equal("Showtanz im Händlerraum", result);
    }

    [Fact]
    public void RemoveParts_ShouldKeepTitle_WhenNothingWouldBeLeft()
    {
        // Arrange
        const string Title = "Die Trödel-Show mit Horst Lichter";

        // Act
        var result = TitleCleanup.RemoveParts(Title, Title);

        // Assert
        Assert.Equal(Title, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void RemoveParts_ShouldKeepTitle_WhenNothingIsConfigured(string? configured)
    {
        // Arrange
        const string Title = "Taschenuhr - Die Trödel-Show mit Horst Lichter";

        // Act
        var result = TitleCleanup.RemoveParts(Title, configured);

        // Assert
        Assert.Equal(Title, result);
    }

    [Fact]
    public void RemoveParts_ShouldKeepTitle_WhenItTakesTooLong()
    {
        // Arrange: no real title is like this
        var title = "Taschenuhr" + new string(' ', 200_000) + "x";

        // Act
        var result = TitleCleanup.RemoveParts(title, "-");

        // Assert
        Assert.Equal(title, result);
    }
}
