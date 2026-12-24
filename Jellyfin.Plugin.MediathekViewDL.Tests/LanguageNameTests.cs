using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class LanguageNameTests
{
    [Theory]
    [InlineData("deu", "Deutsch")]
    [InlineData("fra", "Französisch")]
    [InlineData("und", "Originalversion")]
    [InlineData("xyz", "xyz")]
    [InlineData("", "")]
    public void Get_ShouldBeGerman_WhateverTheLanguageOfTheServer(string code, string expected)
    {
        // Arrange
        var before = CultureInfo.CurrentUICulture;
        var server = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.CurrentUICulture = server;
        try
        {
            // Act
            var name = LanguageName.Get(code);

            // Assert
            Assert.Equal(expected, name);
            Assert.Equal(server, CultureInfo.CurrentUICulture);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
