using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class FileNameBuilderServiceTests
    {
        private readonly Mock<ILogger<FileNameBuilderService>> _loggerMock;
        private readonly Mock<IConfigurationProvider> _configProviderMock;
        private readonly Mock<ILibraryManager> _libraryManagerMock;

        public FileNameBuilderServiceTests()
        {
            _loggerMock = new Mock<ILogger<FileNameBuilderService>>();
            _configProviderMock = new Mock<IConfigurationProvider>();
            _libraryManagerMock = new Mock<ILibraryManager>();
            _libraryManagerMock.Setup(x => x.GetVirtualFolders(It.IsAny<bool>())).Returns(new List<VirtualFolderInfo>());
        }

        [Fact]
        public void SanitizeFileName_ShouldRemoveInvalidCharacters()
        {
            // Arrange
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);
            string unsafeName = "File/Name:With*Invalid?Chars";

            // Act
            string sanitized = service.SanitizeFileName(unsafeName);

            // Assert
            Assert.DoesNotContain("/", sanitized);
            Assert.DoesNotContain(":", sanitized);
            Assert.DoesNotContain("*", sanitized);
            Assert.DoesNotContain("?", sanitized);
        }

        [Fact]
        public void SanitizeDirectoryName_ShouldRemoveInvalidCharacters()
        {
            // Arrange
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);
            string unsafeName = "Folder/Name:With*Invalid?Chars";

            // Act
            string sanitized = service.SanitizeDirectoryName(unsafeName);

            // Assert
            Assert.DoesNotContain("/", sanitized);
            Assert.DoesNotContain(":", sanitized);
            Assert.DoesNotContain("*", sanitized);
            Assert.DoesNotContain("?", sanitized);
        }

        private FileNameBuilderService CreateServiceWithDownloadPath()
        {
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            return new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);
        }

        private static VideoInfo CreateEpisode(string title, int episode) => new()
        {
            Title = title,
            Language = "deu",
            SeasonNumber = 2026,
            EpisodeNumber = episode,
            IsShow = true
        };

        [Fact]
        public void GenerateDownloadPaths_ShouldUseTwoDigitEpisodes_ByDefault()
        {
            // Arrange
            var service = CreateServiceWithDownloadPath();
            var subscription = new Subscription { Name = "Bares" };

            // Act
            var paths = service.GenerateDownloadPaths(CreateEpisode("Folge", 5), subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal("S2026E05 - Folge.mkv", Path.GetFileName(paths.MainFilePath));
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldUseThreeDigitEpisodes_WhenEnabled()
        {
            // Arrange
            var service = CreateServiceWithDownloadPath();
            var subscription = new Subscription { Name = "Bares", Metadata = new MetadataSettings { ThreeDigitEpisodeNumbers = true } };

            // Act
            var paths = service.GenerateDownloadPaths(CreateEpisode("Folge", 5), subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal("S2026E005 - Folge.mkv", Path.GetFileName(paths.MainFilePath));
            Assert.Equal("S2026E005 - Folge.nfo", Path.GetFileName(paths.NfoFilePath));
        }

        [Theory]
        [InlineData("Der Weg zurück", false, "", "S2026E08 - Der Weg zurück - part2")]
        [InlineData("Der Weg zurück", false, " - Der Bergdoktor", "S2026E08 - Der Weg zurück - Der Bergdoktor - part2")]
        [InlineData("Der Weg zurück (2) (S2026/E08)", true, "", "Der Weg zurück (2) (S2026_E08)")] // already tells the parts apart
        public void GenerateDownloadPaths_ShouldEndWithThePart_OfASplitEpisode(string title, bool keepOriginalTitle, string suffix, string expectedName)
        {
            // Arrange
            var service = CreateServiceWithDownloadPath();
            var subscription = new Subscription { Name = "Der Bergdoktor", Metadata = new MetadataSettings { KeepOriginalTitle = keepOriginalTitle, FileNameSuffix = suffix } };
            var episode = CreateEpisode(title, 8) with { PartNumber = 2 };

            // Act
            var paths = service.GenerateDownloadPaths(episode, subscription, DownloadContext.Subscription);
            var audioDescription = service.GenerateDownloadPaths(episode with { HasAudiodescription = true }, subscription, DownloadContext.Subscription);

            // Assert: Jellyfin finds audio and subtitles by the name of the video.
            Assert.Equal(expectedName + ".mkv", Path.GetFileName(paths.MainFilePath));
            Assert.Equal(expectedName + ".nfo", Path.GetFileName(paths.NfoFilePath));
            Assert.StartsWith(expectedName + ".deu.", Path.GetFileName(paths.SubtitleFilePath), StringComparison.Ordinal);
            Assert.Equal(expectedName + ".[AD].deu.mka", Path.GetFileName(audioDescription.MainFilePath));
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldAppendFileNameSuffix_ToFilesOnly()
        {
            // Arrange
            var service = CreateServiceWithDownloadPath();
            var subscription = new Subscription
            {
                Name = "Bares",
                Metadata = new MetadataSettings { ThreeDigitEpisodeNumbers = true, FileNameSuffix = " - Die Trödel-Show mit Horst Lichter" }
            };
            var episode = CreateEpisode("Wer setzt sich ins Eis?", 223);

            // Act
            var paths = service.GenerateDownloadPaths(episode, subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal("S2026E223 - Wer setzt sich ins Eis_ - Die Trödel-Show mit Horst Lichter.mkv", Path.GetFileName(paths.MainFilePath));
            Assert.Equal("S2026E223 - Wer setzt sich ins Eis_ - Die Trödel-Show mit Horst Lichter.nfo", Path.GetFileName(paths.NfoFilePath));
            Assert.Equal("Wer setzt sich ins Eis?", episode.Title);
        }

        [Theory]
        [InlineData("Wer setzt sich ins Eis?", " - Die Trödel-Show mit Horst Lichter", "Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter")]
        [InlineData("Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter", " - Die Trödel-Show mit Horst Lichter", "Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter")]
        [InlineData("Wer setzt sich ins Eis? - die trödel-show mit horst lichter", " - Die Trödel-Show mit Horst Lichter", "Wer setzt sich ins Eis? - die trödel-show mit horst lichter")]
        [InlineData("Titel", "- Die Trödel-Show mit Horst Lichter", "Titel - Die Trödel-Show mit Horst Lichter")]
        [InlineData("Titel", null, "Titel")]
        [InlineData("Titel", "", "Titel")]
        public void AppendFileNameSuffix_ShouldAppendOnce(string title, string? suffix, string expected)
        {
            // Arrange / Act
            var result = DownloadPlanner.AppendFileNameSuffix(title, suffix);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldStorePlainLanguageAsAMarkedAudioTrack()
        {
            // Arrange - without a marker it got the same name as the regular version.
            var service = CreateServiceWithDownloadPath();
            var subscription = new Subscription { Name = "Bares" };
            var episode = CreateEpisode("Folge", 5);
            episode.HasClearLanguage = true;

            // Act
            var paths = service.GenerateDownloadPaths(episode, subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal(FileType.Audio, paths.MainType);
            Assert.Equal("S2026E05 - Folge.[KS].deu.mka", Path.GetFileName(paths.MainFilePath));
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldReturnValidPaths_ForSimpleVideo()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo
            {
                Title = "TestVideo",
                Language = "deu"
            };

            var subscription = new Subscription { Name = "TestSub" };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            Assert.True(paths.IsValid);
            Assert.Equal(Path.Combine("/tmp/downloads", "TestVideo"), paths.DirectoryPath);
            Assert.EndsWith("TestVideo.mkv", paths.MainFilePath);
            Assert.EndsWith("TestVideo.deu.ttml", paths.SubtitleFilePath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldIncludeTopicFolder_ForMovie_WhenEnabled()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            config.Paths.UseTopicForMoviePath = true;

            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo
            {
                Title = "TestMovie",
                IsShow = false,
                Language = "deu"
            };

            var subscription = new Subscription { Name = "TestTopic" };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal(Path.Combine("/tmp/downloads", "TestTopic", "TestMovie"), paths.DirectoryPath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldHandleSeasonEpisodeNumbering()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo
            {
                Title = "EpisodeTitle",
                IsShow = true,
                SeasonNumber = 1,
                EpisodeNumber = 5,
                Language = "deu"
            };

            var subscription = new Subscription { Name = "MySeries" };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            // Expected folder: /tmp/downloads/MySeries/Staffel 1
            var expectedDir = Path.Combine("/tmp/downloads", "MySeries", "Staffel 1");
            Assert.Equal(expectedDir, paths.DirectoryPath);

            // Expected file: S01E05 - EpisodeTitle.mkv
            Assert.Contains("S01E05 - EpisodeTitle.mkv", paths.MainFilePath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldUseSubscriptionPath_IfSet()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo { Title = "Test" };
            var subscription = new Subscription 
            { 
                Name = "TestSub", 
                Download = new DownloadSettings { DownloadPath = "/custom/path/MyShow" }
            };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            Assert.Equal(Path.Combine("/custom/path/MyShow", "Test"), paths.DirectoryPath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldHandleTrailers_WhenTreatNonEpisodesAsExtrasEnabled()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo { Title = "Trailer", IsTrailer = true };
            var subscription = new Subscription 
            { 
                Name = "TestSub", 
                Series = new SeriesSettings { TreatNonEpisodesAsExtras = true }
            };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            Assert.EndsWith("trailers", paths.DirectoryPath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldAppendLanguage_WhenNotGerman()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo 
            { 
                Title = "EnglishMovie", 
                Language = "eng" 
            };
            var subscription = new Subscription { Name = "TestSub" };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            // Expect: EnglishMovie.eng.mka (audio only by default for non-German unless configured otherwise)
            // Wait, logic says: if (videoInfo.Language == "deu" || subscription.DownloadFullVideoForSecondaryAudio) -> .mkv
            // else -> .mka
            
            Assert.Contains(".eng.mka", paths.MainFilePath);
        }

         [Fact]
        public void GenerateDownloadPaths_ShouldReturnMkv_WhenNotGerman_AndDownloadFullVideoEnabled()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var videoInfo = new VideoInfo 
            { 
                Title = "EnglishMovie", 
                Language = "eng" 
            };
            var subscription = new Subscription 
            { 
                Name = "TestSub",
                Download = new DownloadSettings { DownloadFullVideoForSecondaryAudio = true }
            };

            // Act
            var paths = service.GenerateDownloadPaths(videoInfo, subscription, DownloadContext.Subscription);

            // Assert
            Assert.Contains(".eng.mkv", paths.MainFilePath);
        }

        [Fact]
        public void GenerateDownloadPaths_ShouldUseSpecificDefaultPaths_WhenConfigured()
        {
            // Arrange
            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = "/tmp/downloads";
            config.Paths.DefaultSubscriptionShowPath = "/tmp/shows";
            config.Paths.DefaultSubscriptionMoviePath = "/tmp/movies";
            config.Paths.DefaultManualShowPath = "/manual/shows";
            config.Paths.DefaultManualMoviePath = "/manual/movies";

            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            var showInfo = new VideoInfo { Title = "Show", IsShow = true };
            var movieInfo = new VideoInfo { Title = "Movie", IsShow = false };
            var subscription = new Subscription { Name = "Test" };

            // Act
            var subShowPaths = service.GenerateDownloadPaths(showInfo, subscription, DownloadContext.Subscription);
            var subMoviePaths = service.GenerateDownloadPaths(movieInfo, subscription, DownloadContext.Subscription);
            var manualShowPaths = service.GenerateDownloadPaths(showInfo, subscription, DownloadContext.Manual);
            var manualMoviePaths = service.GenerateDownloadPaths(movieInfo, subscription, DownloadContext.Manual);

            // Assert
            Assert.StartsWith("/tmp/shows", subShowPaths.DirectoryPath);
            Assert.StartsWith("/tmp/movies", subMoviePaths.DirectoryPath);
            Assert.StartsWith("/manual/shows", manualShowPaths.DirectoryPath);
            Assert.StartsWith("/manual/movies", manualMoviePaths.DirectoryPath);
        }

        [Fact]
        public void IsPathSafe_ShouldReturnTrue_ForPathsInsideAllowedDirectories()
        {
            // Arrange
            var tempBase = Path.GetTempPath();
            var allowedDir = Path.Combine(tempBase, "Allowed");
            Directory.CreateDirectory(allowedDir);

            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = allowedDir;
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            // Act & Assert
            Assert.True(service.IsPathSafe(Path.Combine(allowedDir, "Subfolder")));
            Assert.True(service.IsPathSafe(allowedDir));
        }

        [Fact]
        public void IsPathSafe_ShouldReturnFalse_ForPathsOutsideAllowedDirectories()
        {
            // Arrange
            var tempBase = Path.GetTempPath();
            var allowedDir = Path.Combine(tempBase, "Allowed");
            var unsafeDir = Path.Combine(tempBase, "Unsafe");
            Directory.CreateDirectory(allowedDir);
            Directory.CreateDirectory(unsafeDir);

            var config = new PluginConfiguration();
            config.Paths.DefaultDownloadPath = allowedDir;
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            // Act & Assert
            Assert.False(service.IsPathSafe(unsafeDir));
            Assert.False(service.IsPathSafe(Path.Combine(allowedDir, "..", "Unsafe")));
        }

        [Fact]
        public void IsPathSafe_ShouldReturnTrue_ForJellyfinLibraryPaths()
        {
            // Arrange
            var tempBase = Path.GetTempPath();
            var libraryDir = Path.Combine(tempBase, "Library");
            Directory.CreateDirectory(libraryDir);

            var config = new PluginConfiguration();
            _configProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            
            _libraryManagerMock.Setup(x => x.GetVirtualFolders(It.IsAny<bool>()))
                .Returns(new List<VirtualFolderInfo> 
                { 
                    new VirtualFolderInfo { Locations = new[] { libraryDir } } 
                });

            var service = new FileNameBuilderService(_loggerMock.Object, _configProviderMock.Object, _libraryManagerMock.Object);

            // Act & Assert
            Assert.True(service.IsPathSafe(Path.Combine(libraryDir, "MyShow")));
        }
    }
}