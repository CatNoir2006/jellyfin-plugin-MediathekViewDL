using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

internal static class EnrichmentTestHelper
{
    /// <summary>
    /// Creates the enrichment service with the sources the plugin registers.
    /// </summary>
    public static EnrichmentService CreateService(IVideoParser videoParser, IArteClient? arteClient = null) => new(
        [new TitleEnricher(videoParser), new ArteUrlEnricher(), new ArtePlaylistEnricher(arteClient ?? Mock.Of<IArteClient>(), new MemoryCache(new MemoryCacheOptions())), new MediathekViewEnricher()],
        Mock.Of<ILogger<EnrichmentService>>());

    /// <summary>
    /// Creates the group merger with the rules the plugin registers.
    /// </summary>
    public static GroupMerger CreateMerger() => new([new MediathekViewGroupingRule(), new ArteGroupingRule()], Mock.Of<ILogger<GroupMerger>>());
}
