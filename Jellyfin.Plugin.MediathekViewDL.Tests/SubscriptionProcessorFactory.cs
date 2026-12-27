using Broadcasters.Api.Ard;
using Broadcasters.Api.Arte;
using Broadcasters.Api.Kika;
using Broadcasters.Api.Zdf;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Ard;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Kika;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using Jellyfin.Plugin.MediathekViewDL.Services.Zdf;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

internal static class SubscriptionProcessorFactory
{
    /// <summary>
    /// Creates a processor with the real services. The history is empty, the queue does nothing and the library
    /// is not read, unless given otherwise.
    /// </summary>
    public static SubscriptionProcessor Create(
        IMediathekViewApiClient apiClient,
        IVideoParser videoParser,
        IConfigurationProvider configurationProvider,
        ILocalMediaScanner? localMediaScanner = null,
        IFileNameBuilderService? fileNameBuilder = null,
        IDownloadHistoryRepository? history = null,
        IDownloadQueueManager? queue = null,
        IVideoQualitySelector? qualitySelector = null,
        IEmbeddedMetadataReader? metadataReader = null,
        IArteClient? arteClient = null,
        IArdClient? ardClient = null,
        IKikaClient? kikaClient = null,
        IZdfClient? zdfClient = null)
    {
        queue ??= Mock.Of<IDownloadQueueManager>();
        history ??= Mock.Of<IDownloadHistoryRepository>();
        if (history is IMocked<IDownloadHistoryRepository> mocked)
        {
            mocked.Mock.Setup(x => x.GetVideosAsync(It.IsAny<Guid>(), It.IsAny<GroupKey>())).ReturnsAsync([]);
            mocked.Mock.Setup(x => x.GetVideosAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync([]);
        }

        qualitySelector ??= CreateQualitySelector();
        metadataReader ??= Mock.Of<IEmbeddedMetadataReader>();
        fileNameBuilder ??= new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationProvider, Mock.Of<ILibraryManager>());

        var sameTitleResolver = new SameTitleResolver(fileNameBuilder, metadataReader, queue);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var arteVersionFinder = new ArteVersionFinder(arteClient ?? Mock.Of<IArteClient>(), cache, Mock.Of<ILogger<ArteVersionFinder>>());
        return new SubscriptionProcessor(
            Mock.Of<ILogger<SubscriptionProcessor>>(),
            apiClient,
            EnrichmentTestHelper.CreateService(videoParser, arteClient),
            EnrichmentTestHelper.CreateMerger(),
            new DuplicateFinder(history, localMediaScanner ?? Mock.Of<ILocalMediaScanner>(), fileNameBuilder, metadataReader),
            fileNameBuilder,
            history,
            configurationProvider,
            queue,
            qualitySelector,
            new DownloadJobFactory(fileNameBuilder, qualitySelector, metadataReader, queue, sameTitleResolver),
            arteVersionFinder,
            [
                arteVersionFinder,
                new ArdVersionFinder(ardClient ?? Mock.Of<IArdClient>(), videoParser, cache, Mock.Of<ILogger<ArdVersionFinder>>()),
                new ZdfVersionFinder(zdfClient ?? Mock.Of<IZdfClient>(), videoParser, cache, Mock.Of<ILogger<ZdfVersionFinder>>()),
                new KikaEpisodeFinder(kikaClient ?? Mock.Of<IKikaClient>(), ardClient ?? Mock.Of<IArdClient>(), apiClient, videoParser, cache, Mock.Of<ILogger<KikaEpisodeFinder>>()),
            ],
            new KnownVideoFinder(history, fileNameBuilder, metadataReader),
            sameTitleResolver);
    }

    /// <summary>
    /// Creates a factory for jobs with the real services.
    /// </summary>
    public static DownloadJobFactory CreateJobFactory(IFileNameBuilderService fileNameBuilder, IVideoQualitySelector? qualitySelector = null, IEmbeddedMetadataReader? metadataReader = null, IDownloadQueueManager? queue = null)
    {
        metadataReader ??= Mock.Of<IEmbeddedMetadataReader>();
        queue ??= Mock.Of<IDownloadQueueManager>();
        return new DownloadJobFactory(fileNameBuilder, qualitySelector ?? CreateQualitySelector(), metadataReader, queue, new SameTitleResolver(fileNameBuilder, metadataReader, queue));
    }

    /// <summary>
    /// Processes a subscription without looking at the decisions.
    /// </summary>
    public static Task<int> ProcessSubscriptionAsync(this ISubscriptionProcessor processor, Subscription subscription, CancellationToken cancellationToken) =>
        processor.ProcessSubscriptionAsync(subscription, new SubscriptionRun(subscription.Id, subscription.Name), cancellationToken);

    /// <summary>
    /// Tests a subscription without looking at the decisions.
    /// </summary>
    public static IAsyncEnumerable<ResultItemDto> TestSubscriptionAsync(this ISubscriptionProcessor processor, Subscription subscription, CancellationToken cancellationToken) =>
        processor.TestSubscriptionAsync(subscription, new SubscriptionRun(subscription.Id, subscription.Name), cancellationToken);

    /// <summary>
    /// Creates a runner that uses the given processor.
    /// </summary>
    public static SubscriptionRunner CreateRunner(ISubscriptionProcessor processor, IConfigurationProvider configurationProvider, ILogger<SubscriptionRunner>? logger = null, ISubscriptionRunRepository? repository = null) => new(
        new ServiceCollection().AddSingleton(processor).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        configurationProvider,
        repository ?? Mock.Of<ISubscriptionRunRepository>(),
        logger ?? Mock.Of<ILogger<SubscriptionRunner>>());

    /// <summary>
    /// Creates a selector that takes the quality the entry names, without looking into the streams.
    /// </summary>
    public static VideoQualitySelector CreateQualitySelector() => new(Mock.Of<ILogger<VideoQualitySelector>>(), Mock.Of<IFFmpegService>());
}
