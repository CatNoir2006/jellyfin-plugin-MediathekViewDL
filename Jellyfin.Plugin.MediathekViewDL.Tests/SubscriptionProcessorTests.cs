using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using MediathekView.Api;
using MediathekView.Api.Converters;
using MediathekView.Api.External;
using MediathekView.Api.External.Models;
using MediathekView.Api.Exceptions;
using MediathekView.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class SubscriptionProcessorTests
    {
        private readonly Mock<ILogger<SubscriptionProcessor>> _loggerMock;
        private readonly Mock<IMediathekViewApiClient> _apiClientMock;
        private readonly Mock<IVideoParser> _videoParserMock;
        private readonly Mock<ILocalMediaScanner> _localMediaScannerMock;
        private readonly Mock<IFileNameBuilderService> _fileNameBuilderServiceMock;
        private readonly Mock<IFFmpegService> _ffmpegServiceMock;
        private readonly Mock<IDownloadHistoryRepository> _downloadHistoryRepositoryMock;
        private readonly Mock<IConfigurationProvider> _configurationProviderMock;
        private readonly Mock<IDownloadQueueManager> _downloadQueueManagerMock;
        private readonly IVideoQualitySelector _qualitySelector;
        private readonly SubscriptionProcessor _processor;

        public SubscriptionProcessorTests()
        {
            _loggerMock = new Mock<ILogger<SubscriptionProcessor>>();
            _apiClientMock = new Mock<IMediathekViewApiClient>();
            _videoParserMock = new Mock<IVideoParser>();
            _localMediaScannerMock = new Mock<ILocalMediaScanner>();
            _fileNameBuilderServiceMock = new Mock<IFileNameBuilderService>();
            _ffmpegServiceMock = new Mock<IFFmpegService>();
            _downloadHistoryRepositoryMock = new Mock<IDownloadHistoryRepository>();
            _configurationProviderMock = new Mock<IConfigurationProvider>();
            _downloadQueueManagerMock = new Mock<IDownloadQueueManager>();

            // Default setup: Probing returns null (resolution unknown, fallback estimate used)
            _configurationProviderMock
                .Setup(x => x.Configuration)
                .Returns(new PluginConfiguration());

            _qualitySelector = CreateQualitySelector(_ffmpegServiceMock);

            _processor = new SubscriptionProcessor(
                _loggerMock.Object,
                _apiClientMock.Object,
                EnrichmentTestHelper.CreateService(_videoParserMock.Object),
                EnrichmentTestHelper.CreateMerger(),
                _localMediaScannerMock.Object,
                _fileNameBuilderServiceMock.Object,
                _ffmpegServiceMock.Object,
                _downloadHistoryRepositoryMock.Object,
                _configurationProviderMock.Object,
                _downloadQueueManagerMock.Object,
                _qualitySelector
            );
        }

        private static VideoQualitySelector CreateQualitySelector(Mock<IFFmpegService> ffmpegServiceMock)
        {
            return new VideoQualitySelector(
                new Mock<ILogger<VideoQualitySelector>>().Object,
                ffmpegServiceMock.Object);
        }

        [Theory]
        [InlineData("eng", false, null, false)] // not in "deu"
        [InlineData("deu", true, null, false)] // plain language, switch off
        [InlineData("deu", true, true, true)] // plain language, switch on
        [InlineData("deu", false, null, true)]
        public async Task GetJobsForSubscriptionAsync_ShouldHonourLanguageListAndPlainLanguageSwitch(string language, bool clearLanguage, bool? allowClearLanguage, bool expectedJob)
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { SelectedAudioLanguages = { "deu" } },
                Accessibility = new AccessibilitySettings { AllowClearLanguage = allowClearLanguage ?? false }
            };
            var item = new ResultItem { Id = "123", Title = "Folge", UrlVideo = "http://test.com/video.mp4" };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Folge", Language = language, HasClearLanguage = clearLanguage });
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Equal(expectedJob ? 1 : 0, jobs.Count);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldRemoveTitlePartsFromNfoTitleOnly()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "Bares für Rares - die tägliche Show",
                Metadata = new MetadataSettings { CreateNfo = true, TitleRemovals = "Die Trödel-Show mit Horst Lichter" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter",
                UrlVideo = "http://test.com/video.mp4"
            };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = item.Title, Language = "deu", SeasonNumber = 2026, EpisodeNumber = 223, IsShow = true });
            DownloadPlan? fileNamePlan = null;
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Callback((DownloadPlan plan, DownloadContext _) => fileNamePlan ??= plan)
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv", NfoFilePath = "/tmp/video.nfo" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: the NFO title loses the part, the file name keeps the broadcaster's title.
            var job = Assert.Single(jobs);
            Assert.Equal("Wer setzt sich ins Eis?", job.NfoMetadata?.Title);
            Assert.Equal("Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter", fileNamePlan?.FileTitle);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldReturnJob_WhenNewItemFound()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var job = jobs[0];
            Assert.Equal("123", job.ItemId);
            Assert.Equal("TestTitle", job.Title);
            Assert.Single(job.DownloadItems);
            Assert.Equal("http://test.com/video.mp4", job.DownloadItems.First().SourceUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_IfFoundLocally_AndEnhancedDetectionEnabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem { Id = "456", Title = "ExistingTitle" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "ExistingTitle", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            // Simulate local cache containing this item
            var localCache = new LocalEpisodeCache();
            // VideoInfo defaults: SeasonNumber=null, EpisodeNumber=null, AbsoluteEpisodeNumber=null
            // But we can force match by setting absolute number
            videoInfo.AbsoluteEpisodeNumber = 100;
            localCache.Add(null, null, 100, "path/to/file.mp4", "deu");

            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub"))
               .Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: remembered, so that it is not looked for again
            Assert.Empty(jobs);
            _downloadHistoryRepositoryMock.Verify(x => x.AddAsync(string.Empty, "456", subscription.Id, "path/to/file.mp4", "ExistingTitle", "deu"), Times.Once);
        }

        [Theory]
        [InlineData(true, false, false)] // processed before
        [InlineData(true, true, true)] // but the subscription ignores that
        [InlineData(false, false, true)]
        public async Task GetEligibleItemsAsync_ShouldHonourTheHistory_UnlikeTheChannel(bool isProcessed, bool ignoreHistory, bool expectedEligible)
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub", IgnoreHistory = ignoreHistory };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { new() { Id = "123", Title = "TestTitle", UrlVideo = "http://test.com/video.mp4" } },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu" });
            _downloadHistoryRepositoryMock.Setup(x => x.ExistsByItemIdAndSubscriptionIdAsync("123", subscription.Id)).ReturnsAsync(isProcessed);

            // Act
            var eligible = await _processor.GetEligibleItemsAsync(subscription, CancellationToken.None).ToListAsync();
            var channelItems = await _processor.GetChannelItemsAsync(subscription, CancellationToken.None).ToListAsync();

            // Assert
            Assert.Equal(expectedEligible ? 1 : 0, eligible.Count);
            Assert.Single(channelItems);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_AudioDescription_IfDisabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { AllowAudioDescription = false }
            };
            var item = new ResultItem { Id = "123", Title = "AD Content" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "AD Content", HasAudiodescription = true };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldCreateSubtitleJob_WhenEnabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideo = "http://video.mp4",
                UrlSubtitle = "http://subs.ttml"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4", SubtitleFilePath = "/tmp/s.ttml" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var job = jobs[0];
            Assert.Equal(2, job.DownloadItems.Count); // Video + Subtitle
            Assert.Contains(job.DownloadItems, d => d.JobType == DownloadType.SubtitleDownload && d.SourceUrl == "http://subs.ttml");
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldEmbedSubtitleUrl_WhenSubtitleDownloadIsDisabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideo = "http://video.mp4",
                UrlSubtitle = "http://subs.vtt"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4", SubtitleFilePath = "/tmp/s.ttml" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            var job = Assert.Single(jobs);
            Assert.DoesNotContain(job.DownloadItems, d => d.JobType == DownloadType.SubtitleDownload);
            Assert.Equal("http://subs.vtt", job.MediaMetadata?.SubtitleUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldExcludeUnprobeableStream_AndUseNextQuality_WhenStrictResolution()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { StrictResolution = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4",
                UrlVideoLow = "http://low.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Probing: HD fails (invalid/unmeasurable), SD=720p, Low=480p
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://hd.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://sd.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LocalMediaInfo { FilePath = "http://sd.mp4", Height = 720 });
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://low.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LocalMediaInfo { FilePath = "http://low.mp4", Height = 480 });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            // The unprobeable HD stream is excluded by StrictResolution; the next best (SD) is used.
            Assert.Single(jobs);
            Assert.Equal("http://sd.mp4", jobs[0].DownloadItems.First().SourceUrl);
            _ffmpegServiceMock.Verify(x => x.GetMediaInfoAsync("http://low.mp4", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepHighestStream_ViaEstimate_WhenProbeFails_AndNotStrict()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Probing fails for every stream (resolution unknown)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            // Without StrictResolution the quality index estimate keeps the highest stream first.
            Assert.Single(jobs);
            Assert.Equal("http://hd.mp4", jobs[0].DownloadItems.First().SourceUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldRespectMaxHeight_WhenRangeConfigured()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { MaxHeight = 720, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4",
                UrlVideoLow = "http://low.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Proberesulte: HD=1080p (excluded), SD=720p (matches), Low=480p (matches, lower rank)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string url, CancellationToken _) =>
                {
                    var height = url switch
                    {
                        "http://hd.mp4" => 1080,
                        "http://sd.mp4" => 720,
                        _ => 480
                    };
                    return Task.FromResult<LocalMediaInfo?>(new LocalMediaInfo { FilePath = url, Height = height });
                });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Equal("http://sd.mp4", jobs[0].DownloadItems.First().SourceUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_WhenNoStreamMatchesRange()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { MaxHeight = 360, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string url, CancellationToken _) => Task.FromResult<LocalMediaInfo?>(new LocalMediaInfo { FilePath = url, Height = 720 }));

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_WhenAllStreamsAreUnprobeable_AndStrictResolution()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { StrictResolution = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Fail all probes (URLs invalid or resolution unmeasurable)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs); // Should not create a job
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_IfFoundInHistoryByUrl_AndItemIdChanged()
        {
            // Arrange
            // The API re-published the same video under a new item ID, but the video URL is identical.
            // The download history must still detect the duplicate by URL to avoid re-downloading.
            var subscription = new Subscription { Id = Guid.NewGuid(), Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "new-id",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByItemIdAndSubscriptionIdAsync("new-id", subscription.Id))
                .ReturnsAsync(false);
            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByAnyUrlAndSubscriptionIdAsync(It.IsAny<IEnumerable<string>>(), subscription.Id))
                .ReturnsAsync(true);

            var config = new PluginConfiguration();
            config.Subscriptions.Add(subscription);
            _configurationProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            _configurationProviderMock.Setup(x => x.Configuration).Returns(config);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task ProcessSubscriptionAsync_ShouldQueueJobsAndUpdateTimestamp()
        {
            // Arrange
            var subscription = new Subscription { Id = Guid.NewGuid(), Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<DownloadPlan>(), It.IsAny<DownloadContext>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            var config = new PluginConfiguration();
            config.Subscriptions.Add(subscription);
            _configurationProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            _configurationProviderMock.Setup(x => x.Configuration).Returns(config);

            // Act
            var count = await _processor.ProcessSubscriptionAsync(subscription, CancellationToken.None);

            // Assert
            Assert.Equal(1, count);
            _downloadQueueManagerMock.Verify(x => x.QueueJob(It.IsAny<DownloadJob>(), subscription.Id), Times.Once);
            Assert.NotEqual(default, subscription.LastDownloadedTimestamp);
        }
    
        [Fact]
        public async Task GetEligibleItemsAsync_ShouldAppendGermanBroadcastTime_NotUtc()
        {
            // Arrange: 18:15 UTC on 5 July is 20:15 in Germany (summer time).
            var subscription = new Subscription
            {
                Name = "TestSub",
                Metadata = new MetadataSettings { AppendDateToTitle = true, AppendTimeToTitle = true }
            };
            var item = new ResultItem
            {
                Id = "1",
                Title = "Nachrichten",
                UrlVideo = "http://test.com/video.mp4",
                Timestamp = new DateTimeOffset(2024, 7, 5, 18, 15, 0, TimeSpan.Zero).ToUnixTimeSeconds()
            };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Nachrichten", Language = "deu" });

            // Act
            var eligible = new List<PlannedVersion>();
            await foreach (var entry in _processor.GetEligibleItemsAsync(subscription, CancellationToken.None))
            {
                eligible.Add(entry);
            }

            // Assert
            var (_, plan) = Assert.Single(eligible);
            Assert.Equal("Nachrichten - 2024-07-05 20-15", plan.Title);
        }
}
}
