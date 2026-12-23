using System.Xml.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// An NFO file is either complete or not there, because an existing one is never replaced.
/// </summary>
public sealed class NfoFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nfo-file");
    private readonly NfoService _service = new(Mock.Of<ILogger<NfoService>>());

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("Dänemarks\u0013 beliebtestes\0 Streetfood", "Dänemarks beliebtestes Streetfood")] // a real one from DW
    [InlineData("Zeile 1\nZeile 2\t<b>&</b> \U0001F4FA", "Zeile 1\nZeile 2\t<b>&</b> \U0001F4FA")]
    public void CreateNfo_ShouldLeaveOutWhatXmlDoesNotAllow(string text, string expected)
    {
        // Arrange
        var nfo = CreateItem(text);

        // Act
        var isWritten = _service.CreateNfo(nfo);

        // Assert
        Assert.True(isWritten);
        var root = XDocument.Load(nfo.FilePath).Root!;
        Assert.Equal((expected, expected, expected), (root.Element("title")?.Value, root.Element("plot")?.Value, root.Element("uniqueid")?.Value));
        Assert.False(string.IsNullOrEmpty(root.Element("uniqueid")?.Attribute("type")?.Value));
        Assert.Equal("Film.nfo", Assert.Single(_folder.GetFiles()).Name);
    }

    [Fact]
    public void CreateNfo_ShouldSurviveHalfAnEmoji()
    {
        // Arrange: cut off in the middle by the broadcaster. An attribute cannot hold such a text.
        var nfo = CreateItem("Film " + (char)0xD83D + "!");

        // Act
        var isWritten = _service.CreateNfo(nfo);

        // Assert
        Assert.True(isWritten);
        Assert.Equal("Film \uFFFD!", XDocument.Load(nfo.FilePath).Root?.Element("title")?.Value);
    }

    [Fact]
    public void CreateNfo_ShouldLeaveNothingBehind_WhenItFails()
    {
        // Arrange: a folder with the name of the file, so it fails after everything is written
        var nfo = CreateItem("Film");
        Directory.CreateDirectory(nfo.FilePath);

        // Act
        var isWritten = _service.CreateNfo(nfo);

        // Assert
        Assert.False(isWritten);
        Assert.Empty(_folder.GetFiles());
    }

    [Fact]
    public void CreateNfo_ShouldReplaceTheOldFile()
    {
        // Arrange
        var nfo = CreateItem("Film");
        File.WriteAllText(nfo.FilePath, new string('x', 10_000));

        // Act
        var isWritten = _service.CreateNfo(nfo);

        // Assert
        Assert.True(isWritten);
        Assert.Equal("Film", XDocument.Load(nfo.FilePath).Root?.Element("title")?.Value);
    }

    private NfoDTO CreateItem(string text) => new() { Title = text, Description = text, Id = text, FilePath = Path.Combine(_folder.FullName, "Film.nfo") };
}
