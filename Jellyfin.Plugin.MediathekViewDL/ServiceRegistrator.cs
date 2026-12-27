using System;
using System.IO;
using System.Net.Http;
using Broadcasters.Api.Ard;
using Broadcasters.Api.Arte;
using Broadcasters.Api.Kika;
using Broadcasters.Api.Pictures;
using Broadcasters.Api.Zdf;
using Jellyfin.Plugin.MediathekViewDL.Channels;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services;
using Jellyfin.Plugin.MediathekViewDL.Services.Ard;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Finishing;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Kika;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using Jellyfin.Plugin.MediathekViewDL.Services.Zdf;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using MediathekView.Api;
using MediathekView.Api.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Jellyfin.Plugin.MediathekViewDL
{
    /// <summary>
    /// Registers plugin services.
    /// </summary>
    public class ServiceRegistrator : IPluginServiceRegistrator
    {
        /// <inheritdoc />
        public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        {
            // The clients for requests to the broadcasters send the configured user agent. They connect through Jellyfin's own
            // client, which tries IPv6 and IPv4 in parallel: otherwise broken IPv6 blocks the request for minutes. Several
            // addresses of the same kind are still tried one after the other. A typed client goes by the name of its type.
            serviceCollection.AddTransient<UserAgentHandler>();
            foreach (var clientName in new[] { FileDownloader.HttpClientName, nameof(IHlsLiveStreamDetector), nameof(IDownloadSizeEstimator), nameof(IArteClient), nameof(IArdClient), nameof(IZdfClient), nameof(IKikaClient), nameof(ArtePictureClient), nameof(ArdPictureClient), nameof(ZdfPictureClient), nameof(KikaPictureClient) })
            {
                serviceCollection.AddHttpClient(clientName)
                    .ConfigurePrimaryHttpMessageHandler(services => services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(NamedClient.Default))
                    .AddHttpMessageHandler<UserAgentHandler>();
            }

            // Register the typed client for API with live configuration
            serviceCollection.AddSingleton<IOptionsMonitor<MediathekViewApiClientOptions>, MediathekViewApiClientOptionsMonitor>();
            serviceCollection.AddHttpClient<IMediathekViewApiClient, MediathekViewApiClient>();

            // Database
            serviceCollection.AddSingleton<IDbContextFactory<MediathekViewDlDbContext>, PluginDbContextFactory>();
            serviceCollection.AddSingleton<DatabaseMigrator>();
            serviceCollection.AddHostedService<MigrationHostedService>();

            // A single instance: it lets only one version at a time look for its episode.
            serviceCollection.AddSingleton<IDownloadHistoryRepository, DbDownloadHistoryRepository>();
            serviceCollection.AddSingleton<ISubscriptionRunRepository, DbSubscriptionRunRepository>();

            serviceCollection.AddSingleton<IConfigurationProvider, PluginConfigurationProvider>();
            serviceCollection.AddSingleton<IQueryParser, QueryParser>();
            serviceCollection.AddSingleton<ILanguageDetectionService, LanguageDetectionService>();
            serviceCollection.AddSingleton<IVideoParser, VideoParser>();

            // Sources of facts about an entry; which one wins is decided by their FactSource, not by the order here
            serviceCollection.AddSingleton<IEnricher, TitleEnricher>();
            serviceCollection.AddSingleton<IEnricher, ArteUrlEnricher>();
            serviceCollection.AddSingleton<IEnricher, ArtePlaylistEnricher>();
            serviceCollection.AddSingleton<IEnricher, MediathekViewEnricher>();
            serviceCollection.AddSingleton<IEnrichmentService, EnrichmentService>();

            // Ask the broadcasters for what MediathekView does not say: which versions a programme has, or its season and episode
            serviceCollection.AddHttpClient<IArteClient, ArteClient>();
            serviceCollection.AddHttpClient<IArdClient, ArdClient>();
            serviceCollection.AddHttpClient<IZdfClient, ZdfClient>();
            serviceCollection.AddHttpClient<IKikaClient, KikaClient>();
            serviceCollection.AddSingleton<IOutageLog, OutageLog>();
            serviceCollection.AddTransient<IArteVersionFinder, ArteVersionFinder>();
            serviceCollection.AddTransient<IVersionFinder>(services => services.GetRequiredService<IArteVersionFinder>());
            serviceCollection.AddTransient<IVersionFinder, ArdVersionFinder>();
            serviceCollection.AddTransient<IVersionFinder, ZdfVersionFinder>();
            serviceCollection.AddTransient<IVersionFinder, KikaEpisodeFinder>();

            // Rules for which groups are the same episode
            serviceCollection.AddSingleton<IGroupingRule, MediathekViewGroupingRule>();
            serviceCollection.AddSingleton<IGroupingRule, ArteGroupingRule>();
            serviceCollection.AddSingleton<IGroupMerger, GroupMerger>();

            serviceCollection.AddSingleton<IFileNameBuilderService, FileNameBuilderService>();
            serviceCollection.AddSingleton<ILocalMediaScanner, LocalMediaScanner>();
            // IMediathekViewApiClient is already registered via AddHttpClient above
            serviceCollection.AddTransient<IFFmpegService, FFmpegService>();
            serviceCollection.AddTransient<IFileDownloader, FileDownloader>();
            serviceCollection.AddTransient<IVideoQualitySelector, VideoQualitySelector>();
            serviceCollection.AddTransient<IDuplicateFinder, DuplicateFinder>();
            serviceCollection.AddTransient<IDownloadJobFactory, DownloadJobFactory>();
            serviceCollection.AddTransient<IKnownVideoFinder, KnownVideoFinder>();
            serviceCollection.AddTransient<ISameTitleResolver, SameTitleResolver>();
            serviceCollection.AddTransient<ISubscriptionProcessor, SubscriptionProcessor>();

            // A single instance: it runs one subscription after another and knows the latest runs.
            serviceCollection.AddSingleton<ISubscriptionRunner, SubscriptionRunner>();

            // Live TV
            serviceCollection.AddSingleton<ITunerHost, LiveTv.ZappTunerHost>();
            serviceCollection.AddSingleton<IListingsProvider, LiveTv.ZappListingsProvider>();

            // Virtual channel (no download / STRMs; streams on demand)
            serviceCollection.AddSingleton<IChannel, MediathekChannel>();

            // Register Download Handlers
            serviceCollection.AddTransient<IDownloadHandler, FFmpegDownloadHandler>();
            serviceCollection.AddTransient<IDownloadHandler, SubtitleDownloadHandler>();
            serviceCollection.AddTransient<IDownloadHandler, AudioExtractionHandler>();
            serviceCollection.AddTransient<IDownloadHandler, StreamingUrlHandler>();

            serviceCollection.AddTransient<IDownloadManager, DownloadManager>();

            // Reads HLS playlists before a download, so a live stream is not recorded without end.
            serviceCollection.AddHttpClient<IHlsLiveStreamDetector, HlsLiveStreamDetector>();

            // Keeps disk space free; one instance for all downloads that run at the same time.
            serviceCollection.AddHttpClient<IDownloadSizeEstimator, DownloadSizeEstimator>();
            serviceCollection.AddSingleton<IDiskSpaceGuard, DiskSpaceGuard>();
            serviceCollection.AddSingleton<IDownloadQueueManager, DownloadQueueManager>();

            // Remembers for all downloads whether a library scan is needed, so there is only one.
            serviceCollection.AddSingleton<IDownloadFinisher, DownloadFinisher>();
            serviceCollection.AddSingleton<IUrlValidationService, UrlValidationService>();
            serviceCollection.AddTransient<INfoService, NfoService>();

            // Metadata providers (the providers themselves are discovered by Jellyfin)
            serviceCollection.AddTransient<IEmbeddedMetadataReader, EmbeddedMetadataReader>();
            serviceCollection.AddSingleton<IMediathekMetadataResolver, MediathekMetadataResolver>();

            // Pictures of the broadcasters, for the image provider
            serviceCollection.AddHttpClient<ArtePictureClient>();
            serviceCollection.AddHttpClient<ArdPictureClient>();
            serviceCollection.AddHttpClient<ZdfPictureClient>();
            serviceCollection.AddHttpClient<KikaPictureClient>();
            serviceCollection.AddTransient<IPictureClient>(services => services.GetRequiredService<ArtePictureClient>());
            serviceCollection.AddTransient<IPictureClient>(services => services.GetRequiredService<ArdPictureClient>());
            serviceCollection.AddTransient<IPictureClient>(services => services.GetRequiredService<ZdfPictureClient>());
            serviceCollection.AddTransient<IPictureClient>(services => services.GetRequiredService<KikaPictureClient>());

            // Subtitle provider: unlike metadata providers, Jellyfin resolves ISubtitleProvider via DI
            serviceCollection.AddSingleton<ISubtitleProvider, MediathekSubtitleProvider>();
        }
    }
}
