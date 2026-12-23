using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// The limit for reading a title is on the clock. A busy server must not lose what the title says.
/// </summary>
public class VideoParserTimeoutTests
{
    private const string MediaTitle = "Der Weg zurück (S02/E05)";

    private readonly Mock<ILanguageDetectionService> _languageMock = new();
    private readonly VideoParser _parser;

    public VideoParserTimeoutTests()
    {
        _parser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), _languageMock.Object);
    }

    [Fact]
    public void ParseVideoInfo_ShouldTryOnceMore_WhenItTookTooLong()
    {
        // Arrange
        _languageMock
            .SetupSequence(x => x.DetectLanguage(MediaTitle))
            .Throws(new RegexMatchTimeoutException())
            .Returns(new LanguageDetectionResult { LanguageCode = "deu", CleanedTitle = MediaTitle });

        // Act
        var info = _parser.ParseVideoInfo("Zerrissen", MediaTitle);

        // Assert
        Assert.NotNull(info);
        Assert.Equal(("Der Weg zurück", 2, 5), (info.Title, info.SeasonNumber, info.EpisodeNumber));
    }

    [Fact]
    public void ParseVideoInfo_ShouldGiveUp_WhenItTakesTooLongAgain()
    {
        // Arrange: a title made up to take long
        _languageMock.Setup(x => x.DetectLanguage(MediaTitle)).Throws(new RegexMatchTimeoutException());

        // Act
        var act = () => _parser.ParseVideoInfo("Zerrissen", MediaTitle);

        // Assert
        Assert.Throws<RegexMatchTimeoutException>(act);
        _languageMock.Verify(x => x.DetectLanguage(MediaTitle), Times.Exactly(2));
    }

    /// <summary>
    /// Otherwise the first title waits until all of them are compiled, and that counts towards the limit.
    /// </summary>
    [Fact]
    public void Patterns_ShouldBeCompiledWithThePlugin()
    {
        // Arrange
        const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var fromFields = typeof(VideoParser).GetFields(All).Select(field => field.GetValue(_parser)).SelectMany(value => value switch
        {
            Regex pattern => [pattern],
            IEnumerable<Regex> patterns => patterns,
            _ => [],
        });
        var fromMethods = typeof(VideoParser).GetMethods(All)
            .Where(method => method.ReturnType == typeof(Regex) && method.GetParameters().Length == 0)
            .Select(method => (Regex)method.Invoke(_parser, null)!);

        // Act
        var patterns = fromFields.Concat(fromMethods).Distinct().ToList();

        // Assert: a generated pattern has a class of its own
        Assert.True(patterns.Count >= 15);
        Assert.All(patterns, pattern => Assert.NotEqual(typeof(Regex), pattern.GetType()));
    }
}
