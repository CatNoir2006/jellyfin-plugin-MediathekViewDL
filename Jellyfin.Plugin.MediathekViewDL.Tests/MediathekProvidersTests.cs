using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class MediathekProvidersTests
{
    private readonly Mock<IMediathekMetadataResolver> _resolverMock = new();

    private static MediathekItemMetadata Metadata(MediathekMetadataSource source = MediathekMetadataSource.ApiById)
    {
        return new MediathekItemMetadata
        {
            Id = "abc/123=",
            Name = "Zerrissen",
            OriginalTitle = "Folge 5: Zerrissen (S02/E05)",
            Topic = "Tatort",
            Channel = "ARD",
            Description = "Beschreibung",
            Timestamp = new DateTimeOffset(2024, 1, 21, 20, 15, 0, TimeSpan.Zero),
            Duration = TimeSpan.FromMinutes(90),
            WebsiteUrl = "https://www.ardmediathek.de/video/abc",
            SeasonNumber = 2,
            EpisodeNumber = 5,
            Source = source,
        };
    }

    private MediathekEpisodeProvider CreateEpisodeProvider()
    {
        return new MediathekEpisodeProvider(_resolverMock.Object, new Mock<IHttpClientFactory>().Object, new Mock<ILogger<MediathekEpisodeProvider>>().Object);
    }

    [Fact]
    public async Task EpisodeProvider_GetMetadata_ShouldMapResolvedMetadata()
    {
        // Arrange
        _resolverMock.Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>())).ReturnsAsync(Metadata());
        var provider = CreateEpisodeProvider();

        // Act
        var result = await provider.GetMetadata(new EpisodeInfo { Path = "/media/Tatort/S02E05.mkv" }, CancellationToken.None);

        // Assert
        Assert.True(result.HasMetadata);
        Assert.True(result.QueriedById);
        Assert.Equal("de", result.ResultLanguage);
        var episode = result.Item;
        Assert.Equal("Zerrissen", episode.Name);
        Assert.Equal("Beschreibung", episode.Overview);
        Assert.Equal(new DateTime(2024, 1, 21, 20, 15, 0, DateTimeKind.Utc), episode.PremiereDate);
        Assert.Equal(2024, episode.ProductionYear);
        Assert.Equal(new[] { "ARD" }, episode.Studios);
        Assert.Equal(2, episode.ParentIndexNumber);
        Assert.Equal(5, episode.IndexNumber);
        Assert.Equal("abc/123=", episode.GetProviderId(MediathekProviderConstants.IdKey));
        Assert.Equal("https://www.ardmediathek.de/video/abc", episode.GetProviderId(MediathekProviderConstants.WebsiteUrlKey));
    }

    [Fact]
    public async Task EpisodeProvider_GetMetadata_ShouldReturnNoMetadata_WhenNothingIsFound()
    {
        // Arrange
        _resolverMock.Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediathekItemMetadata?)null);
        var provider = CreateEpisodeProvider();

        // Act
        var result = await provider.GetMetadata(new EpisodeInfo(), CancellationToken.None);

        // Assert
        Assert.False(result.HasMetadata);
    }

    [Fact]
    public async Task EpisodeProvider_GetMetadata_ShouldUseSeriesTopicAndDisableSearchForIdentifiedItems()
    {
        // Arrange
        MediathekItemLookup? captured = null;
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .Callback((MediathekItemLookup l, CancellationToken _) => captured = l)
            .ReturnsAsync((MediathekItemMetadata?)null);
        var provider = CreateEpisodeProvider();
        var info = new EpisodeInfo
        {
            Path = "/media/Ordner/Staffel 2/S02E05 - Zerrissen.mkv",
            Name = "S02E05 - Zerrissen",
            IndexNumber = 5,
            ParentIndexNumber = 2,
            SeriesProviderIds = new Dictionary<string, string> { [MediathekProviderConstants.TopicKey] = "Tatort" },
            ProviderIds = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = "123" },
        };

        // Act
        await provider.GetMetadata(info, CancellationToken.None);

        // Assert
        Assert.NotNull(captured);
        Assert.Equal("Tatort", captured!.SeriesTopic);
        Assert.Equal(2, captured.SeasonNumber);
        Assert.Equal(5, captured.EpisodeNumber);
        Assert.True(captured.IsEpisode);
        Assert.False(captured.AllowSearch);
    }

    [Fact]
    public async Task EpisodeProvider_GetMetadata_ShouldFallBackToSeriesFolderName_WhenNoTopicIsStored()
    {
        // Arrange
        MediathekItemLookup? captured = null;
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .Callback((MediathekItemLookup l, CancellationToken _) => captured = l)
            .ReturnsAsync((MediathekItemMetadata?)null);
        var provider = CreateEpisodeProvider();

        // Act
        await provider.GetMetadata(new EpisodeInfo { Path = "/media/Tatort/Staffel 2/S02E05.mkv" }, CancellationToken.None);

        // Assert
        Assert.Equal("Tatort", captured!.SeriesTopic);
        Assert.True(captured.AllowSearch);
    }

    [Fact]
    public async Task EpisodeProvider_GetSearchResults_ShouldReturnResultsWithProviderIds()
    {
        // Arrange
        _resolverMock.Setup(r => r.SearchItemsAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Metadata(MediathekMetadataSource.Search) });
        var provider = CreateEpisodeProvider();

        // Act
        var results = (await provider.GetSearchResults(new EpisodeInfo { Name = "Zerrissen" }, CancellationToken.None)).ToList();

        // Assert
        var result = Assert.Single(results);
        Assert.Equal("Zerrissen (ARD)", result.Name);
        Assert.Equal(MediathekProviderConstants.ProviderName, result.SearchProviderName);
        Assert.Equal("abc/123=", result.ProviderIds[MediathekProviderConstants.IdKey]);
    }

    [Fact]
    public async Task MovieProvider_GetMetadata_ShouldMapResolvedMetadataWithoutEpisodeNumbers()
    {
        // Arrange
        _resolverMock.Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Metadata(MediathekMetadataSource.Search));
        var provider = new MediathekMovieProvider(_resolverMock.Object, new Mock<IHttpClientFactory>().Object, new Mock<ILogger<MediathekMovieProvider>>().Object);

        // Act
        var result = await provider.GetMetadata(new MovieInfo { Name = "Zerrissen" }, CancellationToken.None);

        // Assert
        Assert.True(result.HasMetadata);
        Assert.False(result.QueriedById);
        Assert.Equal("Zerrissen", result.Item.Name);
        Assert.Null(result.Item.IndexNumber);
        Assert.Equal(new[] { "ARD" }, result.Item.Studios);

        // The broadcast date is not the release date of a movie.
        Assert.Null(result.Item.PremiereDate);
        Assert.Null(result.Item.ProductionYear);
    }

    [Fact]
    public async Task SeriesProvider_GetMetadata_ShouldUseTopicAsNameAndChannelAsStudio()
    {
        // Arrange
        _resolverMock
            .Setup(r => r.ResolveSeriesAsync("Ordner", "/media/Ordner", It.IsAny<IReadOnlyDictionary<string, string>>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediathekSeriesMetadata("Tatort", "ARD"));
        var provider = new MediathekSeriesProvider(_resolverMock.Object, new Mock<IHttpClientFactory>().Object, new Mock<ILogger<MediathekSeriesProvider>>().Object);

        // Act
        var result = await provider.GetMetadata(new SeriesInfo { Name = "Ordner", Path = "/media/Ordner" }, CancellationToken.None);

        // Assert
        Assert.True(result.HasMetadata);
        Assert.Equal("Tatort", result.Item.Name);
        Assert.Equal(new[] { "ARD" }, result.Item.Studios);
        Assert.Equal("Tatort", result.Item.GetProviderId(MediathekProviderConstants.TopicKey));
    }

    [Fact]
    public void ExternalId_ShouldSupportEpisodesAndMoviesOnly()
    {
        // Arrange
        var externalId = new MediathekExternalId();

        // Act
        var supportsEpisode = externalId.Supports(new Episode());
        var supportsMovie = externalId.Supports(new Movie());
        var supportsSeries = externalId.Supports(new Series());

        // Assert
        Assert.True(supportsEpisode);
        Assert.True(supportsMovie);
        Assert.False(supportsSeries);
        Assert.Equal(MediathekProviderConstants.IdKey, externalId.Key);
    }

    [Fact]
    public void ExternalUrlProvider_ShouldReturnWebsiteUrl_WhenAvailable()
    {
        // Arrange
        var episode = new Episode { Name = "Zerrissen" };
        episode.SetProviderId(MediathekProviderConstants.IdKey, "abc");
        episode.SetProviderId(MediathekProviderConstants.WebsiteUrlKey, "https://www.ardmediathek.de/video/abc");

        // Act
        var urls = new MediathekExternalUrlProvider().GetExternalUrls(episode).ToList();

        // Assert
        Assert.Equal(new[] { "https://www.ardmediathek.de/video/abc" }, urls);
    }

    [Fact]
    public void ExternalUrlProvider_ShouldReturnSearchLink_WhenOnlyIdOrTopicIsKnown()
    {
        // Arrange
        var movie = new Movie { Name = "Der Film" };
        movie.SetProviderId(MediathekProviderConstants.IdKey, "abc");
        var series = new Series { Name = "Tatort" };
        series.SetProviderId(MediathekProviderConstants.TopicKey, "Tatort");

        // Act
        var movieUrls = new MediathekExternalUrlProvider().GetExternalUrls(movie).ToList();
        var seriesUrls = new MediathekExternalUrlProvider().GetExternalUrls(series).ToList();

        // Assert
        Assert.Equal(new[] { "https://mediathekviewweb.de/#query=Der%20Film" }, movieUrls);
        Assert.Equal(new[] { "https://mediathekviewweb.de/#query=%23Tatort" }, seriesUrls);
    }

    [Fact]
    public void ExternalUrlProvider_ShouldReturnNothing_ForForeignItems()
    {
        // Arrange
        var movie = new Movie { Name = "Der Film" };
        movie.SetProviderId(MetadataProvider.Tmdb, "123");

        // Act
        var urls = new MediathekExternalUrlProvider().GetExternalUrls(movie).ToList();

        // Assert
        Assert.Empty(urls);
    }
}
