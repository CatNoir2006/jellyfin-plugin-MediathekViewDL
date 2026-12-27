using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Common;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.MediathekViewDL.Channels;

/// <summary>
/// Exposes the items of virtual subscriptions as a Jellyfin channel. Items are streamed on demand
/// directly from the Mediathek URL without downloading files or creating STRMs.
/// </summary>
public class MediathekChannel : IChannel, IRequiresMediaInfoCallback, IDisposable
{
    private const string FolderPrefix = "vsub:";
    private const string ItemPrefix = "vitem:";

    // An item that is not cached has to be searched for before it plays. By default, a subscription finds up to 5000.
    private const int MaxCacheEntries = 20_000;

    // Setup caching Settings
    private static readonly TimeSpan _cacheEntryLifetime = TimeSpan.FromMinutes(30);
    private static readonly MemoryCacheEntryOptions _defaultCacheOptions = new MemoryCacheEntryOptions()
        .SetAbsoluteExpiration(_cacheEntryLifetime)
        .SetSize(1);

    // How long nobody searches again for an item that is not there. Not longer: MediathekView or a broadcaster can have been
    // too slow, and the next search has the answers of the last one.
    private static readonly MemoryCacheEntryOptions _listingCacheOptions = new MemoryCacheEntryOptions()
        .SetAbsoluteExpiration(TimeSpan.FromMinutes(1))
        .SetSize(1);

    // A playlist of arte has a dozen tracks, that alone can take more than four seconds. Without an answer Jellyfin converts the video.
    private static readonly TimeSpan _probeTimeout = TimeSpan.FromSeconds(10);

    private readonly ILogger<MediathekChannel> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ISubscriptionProcessor _subscriptionProcessor;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IUrlValidationService _urlValidationService;

    // Cache of channel item id -> the API result used to resolve the stream URL on playback.
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions { SizeLimit = MaxCacheEntries });

    private readonly SemaphoreSlim _searchLock = new(1);

    // The state (DataVersion) the cache was built from; a mismatch invalidates all entries.
    private string? _cacheStateKey;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekChannel"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="subscriptionProcessor">The subscription processor.</param>
    /// <param name="mediaEncoder">Jellyfin's media encoder.</param>
    /// <param name="urlValidationService">The stream URL validation service.</param>
    public MediathekChannel(
        ILogger<MediathekChannel> logger,
        IConfigurationProvider configurationProvider,
        ISubscriptionProcessor subscriptionProcessor,
        IMediaEncoder mediaEncoder,
        IUrlValidationService urlValidationService)
    {
        _logger = logger;
        _configurationProvider = configurationProvider;
        _subscriptionProcessor = subscriptionProcessor;
        _mediaEncoder = mediaEncoder;
        _urlValidationService = urlValidationService;
    }

    /// <inheritdoc />
    public string Name => "Mediathek (Virtual)";

    /// <inheritdoc />
    public string Description => "Sendungen der virtuellen Abos – on demand direkt aus der Mediathek streamen, ohne Download.";

    /// <inheritdoc />
    public string DataVersion
    {
        get
        {
            var config = _configurationProvider.ConfigurationOrNull;
            if (config == null)
            {
                return "1.0";
            }

            var ids = string.Join(
                ",",
                config.Subscriptions
                    .Where(s => s.IsEnabled && s.IsVirtual)
                    .Select(s => s.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture))
                    .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase));

            // Jellyfin caches channel listings while DataVersion stays constant. Bucketing by
            // day forces a daily refresh so newly published items appear without config changes.
            return $"v2:{DateTime.UtcNow:yyyyMMdd}:{ids}";
        }
    }

    /// <inheritdoc />
    public string HomePageUrl => "https://github.com/CatNoir2006/jellyfin-plugin-MediathekViewDL";

    /// <inheritdoc />
    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    /// <inheritdoc />
    public bool IsEnabledFor(string userId) => _configurationProvider
        .ConfigurationOrNull?
        .Subscriptions.Any(s => s is { IsEnabled: true, IsVirtual: true }) ?? false;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedChannelImages() => [];

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
    {
        return Task.FromResult(new DynamicImageResponse { HasImage = false });
    }

    /// <inheritdoc />
    public InternalChannelFeatures GetChannelFeatures()
    {
        return new InternalChannelFeatures
        {
            MediaTypes = [ChannelMediaType.Video],
            ContentTypes = [ChannelMediaContentType.Clip, ChannelMediaContentType.Episode],
            DefaultSortFields = [ChannelItemSortField.PremiereDate, ChannelItemSortField.Name],
            SupportsSortOrderToggle = true,
            SupportsContentDownloading = false
        };
    }

    /// <inheritdoc />
    public async Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return new ChannelItemResult();
        }

        InvalidateStaleCache();

        var virtualSubscriptions = config.Subscriptions
            .Where(s => s is { IsEnabled: true, IsVirtual: true })
            .ToList();

        if (string.IsNullOrEmpty(query.FolderId))
        {
            return BuildFolderListing(virtualSubscriptions);
        }

        if (query.FolderId.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var subscriptionId = query.FolderId.Substring(FolderPrefix.Length);
            var subscription = virtualSubscriptions.FirstOrDefault(s => s.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture) == subscriptionId);
            if (subscription == null)
            {
                return new ChannelItemResult();
            }

            return await BuildItemListingAsync(subscription, cancellationToken).ConfigureAwait(false);
        }

        return new ChannelItemResult();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        if (await FindItemAsync(id, cancellationToken).ConfigureAwait(false) is not { } entry)
        {
            _logger.LogWarning("The channel item '{Id}' is not listed any more.", id);
            return [];
        }

        var url = await _subscriptionProcessor.GetStreamUrlAsync(entry.Subscription, entry.Item, cancellationToken).ConfigureAwait(false);
        for (var i = 0; string.IsNullOrWhiteSpace(url) && i < entry.Alternatives.Count; i++)
        {
            url = await _subscriptionProcessor.GetStreamUrlAsync(entry.Subscription, entry.Alternatives[i], cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            _logger.LogWarning("Could not resolve a stream URL for channel item '{Id}'.", id);
            return [];
        }

        var mediaSource = new MediaSourceInfo
        {
            Protocol = MediaProtocol.Http,
            Id = CreateStableGuid(entry.Item.Id).ToString("N", System.Globalization.CultureInfo.InvariantCulture),
            Path = url,
            IsRemote = true,
            Name = entry.Item.Title,
            RunTimeTicks = GetRunTimeTicks(entry.Item),
            SupportsTranscoding = true,
            SupportsDirectStream = true,
            SupportsDirectPlay = true,

            // For Jellyfin's ffmpeg, when it probes and plays the video: some broadcasters refuse the name it gives itself.
            RequiredHttpHeaders = { [HeaderNames.UserAgent] = UserAgentHandler.GetUserAgent(_configurationProvider) },
        };
        using var probeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCancellation.CancelAfter(_probeTimeout);
        try
        {
            if (await _urlValidationService.ValidateUrlAsync(url, probeCancellation.Token).ConfigureAwait(false))
            {
                var info = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaSource = mediaSource,
                        MediaType = DlnaProfileType.Video,
                    },
                    probeCancellation.Token).ConfigureAwait(false);
                mediaSource.Container = info.Container;
                mediaSource.Bitrate = info.Bitrate;
                mediaSource.MediaStreams = info.MediaStreams;
                HideStreamsJellyfinCannotUse(mediaSource.MediaStreams, entry.Subscription.Download);
            }
        }
        catch (Exception ex) when (ex is FfmpegException or HttpRequestException or ArgumentException or InvalidOperationException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogDebug("Could not detect playback formats for Mediathek item '{Id}'.", id);
        }

        return [mediaSource];
    }

    /// <summary>
    /// Leaves only the best resolution the settings allow, and no subtitles. If Jellyfin converts or repacks a video, it takes the
    /// first video track, and in the playlists of arte that is the smallest one. Subtitles inside of an online video it can only
    /// burn into the picture, and then playing fails because it does not find them.
    /// </summary>
    private static void HideStreamsJellyfinCannotUse(IReadOnlyList<MediaStream>? streams, BaseDownloadSettings settings)
    {
        var videos = (streams ?? []).Where(stream => stream.Type == MediaStreamType.Video).Select(video => new VideoTrack(video.Index, video.Height, video.Codec)).ToList();
        var chosen = VideoTrack.Choose(videos, settings);
        foreach (var hidden in (streams ?? []).Where(stream => stream.Type == MediaStreamType.Subtitle || (stream.Type == MediaStreamType.Video && stream.Index != chosen?.Index)))
        {
            // Not removed: Jellyfin tells ffmpeg the position in this list.
            hidden.Type = MediaStreamType.Data;
        }
    }

    private ChannelItemResult BuildFolderListing(IReadOnlyCollection<Subscription> virtualSubscriptions)
    {
        var items = virtualSubscriptions.Select(subscription => new ChannelItemInfo
        {
            Id = FolderPrefix + subscription.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture),
            Name = subscription.Name,
            Type = ChannelItemType.Folder,
            FolderType = ChannelFolderType.Container,
            MediaType = ChannelMediaType.Video,
            DateCreated = subscription.LastDownloadedTimestamp
        }).ToList();

        return new ChannelItemResult
        {
            Items = items,
            TotalRecordCount = items.Count,
        };
    }

    private async Task<ChannelItemResult> BuildItemListingAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        var items = new List<ChannelItemInfo>();

        await foreach (var version in _subscriptionProcessor.GetChannelItemsAsync(subscription, cancellationToken).ConfigureAwait(false))
        {
            var (item, plan) = version;
            var itemId = ItemPrefix + subscription.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "-" + item.Id;
            _memoryCache.Set(itemId, new ApiResultCacheEntry(subscription, item, version.Alternatives.Select(other => other.Entry).ToList(), DateTimeOffset.UtcNow), _defaultCacheOptions);

            var isEpisode = plan.Kind == PlanKind.Episode;
            var channelItem = new ChannelItemInfo
            {
                Id = itemId,
                Name = VersionLabel.AddTo(plan),
                Overview = item.Description,
                Type = ChannelItemType.Media,
                MediaType = ChannelMediaType.Video,
                ContentType = isEpisode ? ChannelMediaContentType.Episode : ChannelMediaContentType.Clip,
                PremiereDate = item.Timestamp.DateTime,
                ProductionYear = item.Timestamp.Year,
                RunTimeTicks = GetRunTimeTicks(item),
                DateCreated = item.Timestamp.DateTime,
                IndexNumber = plan.EpisodeNumber,
                ParentIndexNumber = plan.SeasonNumber,
            };

            if (!string.IsNullOrWhiteSpace(item.Channel))
            {
                channelItem.Studios = [item.Channel];
            }

            if (!string.IsNullOrWhiteSpace(item.Topic))
            {
                channelItem.SeriesName = item.Topic;
            }

            items.Add(channelItem);
        }

        _memoryCache.Set(GetListingKey(subscription), true, _listingCacheOptions);
        return new ChannelItemResult
        {
            Items = items,
            TotalRecordCount = items.Count,
        };
    }

    private static string GetListingKey(Subscription subscription) => $"listing:{subscription.Id:N}";

    /// <summary>
    /// Finds the entry of an item. Jellyfin keeps the list for three hours, and what somebody has started to watch for much
    /// longer, also after a restart. So if the entry is not known any more, its subscription is searched once more.
    /// </summary>
    private async Task<ApiResultCacheEntry?> FindItemAsync(string id, CancellationToken cancellationToken)
    {
        if (TryGetCache(id, out var entry))
        {
            return entry;
        }

        var subscription = _configurationProvider.ConfigurationOrNull?.Subscriptions
            .FirstOrDefault(s => s is { IsEnabled: true, IsVirtual: true } && id.StartsWith($"{ItemPrefix}{s.Id:N}-", StringComparison.Ordinal));
        if (subscription is null)
        {
            return null;
        }

        await _searchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryGetCache(id, out entry) && !_memoryCache.TryGetValue(GetListingKey(subscription), out _))
            {
                await BuildItemListingAsync(subscription, cancellationToken).ConfigureAwait(false);
            }

            return TryGetCache(id, out entry) ? entry : null;
        }
        finally
        {
            _searchLock.Release();
        }
    }

    /// <summary>
    /// Drops expired cache entries and invalidates the whole cache when the set of enabled
    /// virtual subscriptions (or the daily refresh bucket) changed. Called before listings are
    /// rebuilt so removed subscriptions/items can no longer be resolved for playback.
    /// </summary>
    private void InvalidateStaleCache()
    {
        var stateKey = DataVersion;
        if (_cacheStateKey != stateKey)
        {
            _memoryCache.Clear();
            _cacheStateKey = stateKey;
            return;
        }
    }

    private bool TryGetCache(string id, out ApiResultCacheEntry entry)
    {
        // Die generische Extension-Method TryGetValue<T> wandelt den Wert automatisch um
        return _memoryCache.TryGetValue(id, out entry);
    }

    // MediathekView does not know the duration of every entry, e.g. of livestreams. Jellyfin has null for that.
    private static long? GetRunTimeTicks(MediathekView.Api.Models.ResultItemDto item)
        => item.Duration > TimeSpan.Zero ? item.Duration.Ticks : null;

    /// <summary>
    /// Creates a stable <see cref="Guid"/> from an arbitrary string.
    /// Jellyfin's streaming pipeline Guid.Parse's the MediaSourceId (e.g. for trickplay),
    /// so channel media sources must expose a valid Guid instead of the raw external id.
    /// </summary>
    /// <param name="value">The external identifier to hash.</param>
    /// <returns>A deterministic Guid derived from <paramref name="value"/>.</returns>
    private static Guid CreateStableGuid(string value)
    {
        // Only the first 16 bytes are required to construct a Guid; SHA256 avoids the
        // deprecated MD5 algorithm while remaining deterministic across restarts.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // CA1063 & CA1816: Ruft Dispose(true) und anschließend GC.SuppressFinalize auf
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    /// <param name="disposing">Should Dispose.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            // Verwaltete Ressourcen freigeben
            _memoryCache.Dispose();
            _searchLock.Dispose();
        }

        _disposed = true;
    }

    private readonly record struct ApiResultCacheEntry(
        Subscription Subscription,
        MediathekView.Api.Models.ResultItemDto Item,
        IReadOnlyList<MediathekView.Api.Models.ResultItemDto> Alternatives,
        DateTimeOffset CachedAt);
}
