using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Jellyfin chooses a soundtrack by its language and the mark of the original. An audio description must never play instead of the normal sound.
/// </summary>
public sealed class AudioExtractionLanguageTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("audio");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("deu", false, false, "deu", false, null)]
    [InlineData("fra", false, false, "fra", true, null)]
    [InlineData("deu", true, false, "mis", false, "Audiodeskription (Deutsch)")]
    [InlineData("fra", true, false, "mis", false, "Audiodeskription (Französisch)")]
    [InlineData("und", true, false, "mis", false, "Audiodeskription (Originalversion)")]
    [InlineData("deu", false, true, "mis", false, "Klare Sprache (Deutsch)")]
    public async Task ExecuteAsync_ShouldOnlyNameTheLanguage_OfANormalSoundtrack(string language, bool audioDescription, bool clearLanguage, string expectedLanguage, bool expectedOriginal, string? expectedTitle)
    {
        // Arrange
        (string Language, bool IsOriginal, string? Title) written = default;
        var ffmpeg = new Mock<IFFmpegService>();
        ffmpeg
            .Setup(x => x.ExtractAudioFromWebAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), audioDescription, It.IsAny<string?>(), It.IsAny<MediaMetadata?>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, string code, bool isOriginal, bool _, string? title, MediaMetadata? _, IProgress<double> _, CancellationToken _) =>
            {
                File.WriteAllText(path, "audio");
                written = (code, isOriginal, title);
                return true;
            });
        var configuration = new PluginConfiguration();
        var handler = new AudioExtractionHandler(
            Mock.Of<ILogger<AudioExtractionHandler>>(),
            ffmpeg.Object,
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == configuration && provider.ConfigurationOrNull == configuration),
            Mock.Of<IServerApplicationPaths>());
        var item = new DownloadItem { SourceUrl = "https://ard.de/film.mp4", DestinationPath = Path.Combine(_folder.FullName, "Film.mka"), JobType = DownloadType.AudioExtraction };
        var info = new VideoInfo { Title = "Film", Language = language, HasAudiodescription = audioDescription, HasClearLanguage = clearLanguage };

        // Act
        var success = await handler.ExecuteAsync(item, new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = info }, new Progress<double>(), CancellationToken.None);

        // Assert
        Assert.True(success);
        Assert.Equal((expectedLanguage, expectedOriginal, expectedTitle), written);
    }
}
