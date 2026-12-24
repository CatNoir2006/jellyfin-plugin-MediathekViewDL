using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.External.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// How the search goes through the pages of MediathekViewWeb. Excluded words and dates are not known to its API,
/// they are applied to the results, and a page can get shorter.
/// </summary>
public class SearchPagesTests
{
    private const int PageSize = 10;
    private readonly List<int> _requestedOffsets = [];
    private readonly MediathekViewApiClient _client;
    private readonly PluginConfiguration _configuration = new() { Search = new() { PageSize = PageSize, MaxPages = 4 } };

    public SearchPagesTests() => _client = CreateClient(entries: 35, maxPages: 3);

    [Theory]
    [InlineData(4, new[] { 0, 10, 20, 30 }, new[] { "0", "5", "10", "15", "20", "25", "30" })]
    [InlineData(2, new[] { 0, 10 }, new[] { "0", "5", "10", "15" })]
    public async Task GetEligibleItemsAsync_ShouldLoadEveryPageOnce_WhenAChannelIsExcluded(int maxPages, int[] expectedOffsets, string[] expectedIds)
    {
        // Arrange
        _configuration.Search = _configuration.Search with { MaxPages = maxPages };

        // Act
        var ids = await FindForSubscriptionAsync(_client);

        // Assert
        Assert.Equal(expectedOffsets, _requestedOffsets);
        Assert.Equal(expectedIds, ids);
    }

    [Theory]
    [InlineData(600, 100, 17)]
    [InlineData(1000, 10, 10)]
    [InlineData(2000, 200, 10)] // could be saved before the settings knew the limit
    public async Task GetEligibleItemsAsync_ShouldFindAllReachableEntries(int pageSize, int maxPages, int expectedRequests)
    {
        // Arrange
        _configuration.Search = _configuration.Search with { PageSize = pageSize, MaxPages = maxPages };

        // Act
        var ids = await FindForSubscriptionAsync(CreateClient(entries: 12_000));

        // Assert
        Assert.Equal(expectedRequests, _requestedOffsets.Count);
        Assert.Equal(Enumerable.Range(0, 2000).Select(number => $"{number * 5}"), ids);
    }

    [Fact]
    public async Task SearchAsync_ShouldFillThePage_WhenAChannelIsExcluded()
    {
        // Arrange: the search page only shows this one page, and nobody wants to wait for all of them
        var query = new ApiQueryDto { Size = PageSize, Queries = [_withoutFrench] };

        // Act
        var result = await _client.SearchAsync(query, CancellationToken.None);

        // Assert
        Assert.Equal([0, 10, 20], _requestedOffsets);
        Assert.Equal(["0", "5", "10", "15", "20", "25"], result.Groups.SelectMany(group => group.Versions).Select(version => version.Id));
    }

    [Theory]
    [InlineData(600, 17)]
    [InlineData(2000, 10)]
    public async Task SearchAsync_ShouldStopAtTheLastReachableEntry_WhenThePageStaysEmpty(int pageSize, int expectedRequests)
    {
        // Arrange
        var query = new ApiQueryDto { Size = pageSize, Queries = [_withoutFrench, _withoutFrench with { Query = "ARTE.DE" }] };

        // Act
        var result = await CreateClient(entries: 12_000, maxPages: 100).SearchAsync(query, CancellationToken.None);

        // Assert
        Assert.Empty(result.Groups);
        Assert.Equal(expectedRequests, _requestedOffsets.Count);
    }

    [Fact]
    public async Task SearchAsync_ShouldNotAskForEntriesOutOfReach()
    {
        // Act
        var result = await CreateClient(entries: 12_000).SearchAsync(new ApiQueryDto { Offset = 10_000 }, CancellationToken.None);

        // Assert
        Assert.Empty(result.Groups);
        Assert.Empty(_requestedOffsets);
    }

    private static readonly QueryFieldsDto _withoutFrench = new() { Query = "ARTE.FR", Fields = [QueryFieldType.Channel], IsExclude = true };

    // Only every fifth entry is not from "ARTE.FR".
    private MediathekViewApiClient CreateClient(int entries, int maxPages = 1) => new(
        new HttpClient(new Server(_requestedOffsets, Enumerable.Range(0, entries).Select(CreateEntry).ToList())),
        Mock.Of<ILogger<MediathekViewApiClient>>(),
        Mock.Of<IOptionsMonitor<MediathekViewApiClientOptions>>(monitor => monitor.CurrentValue == new MediathekViewApiClientOptions { MaxSearchPages = maxPages }));

    private async Task<List<string>> FindForSubscriptionAsync(MediathekViewApiClient client)
    {
        var processor = SubscriptionProcessorFactory.Create(
            client,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == _configuration && provider.ConfigurationOrNull == _configuration));
        var subscription = new Subscription { Name = "Beforeigners", Search = new SearchSettings { Criteria = [_withoutFrench] } };
        return await processor.GetEligibleItemsAsync(subscription, CancellationToken.None).Select(version => version.Entry.Id).ToListAsync();
    }

    private static ResultItem CreateEntry(int number) => new()
    {
        Id = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Channel = number % 5 == 0 ? "ARTE.DE" : "ARTE.FR",
        Topic = "Serien",
        Title = $"Beforeigners {number}",
        UrlVideo = $"https://example.org/{number}.mp4",
    };

    // Measured on 2026-12-24: never more than 1000 entries at once, and HTTP 500 beyond the 10,000th.
    private sealed class Server(List<int> requestedOffsets, List<ResultItem> entries) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!;
            var offset = (int)query["offset"]!;
            var size = (int)query["size"]!;
            requestedOffsets.Add(offset);
            if (offset + size > 10_000)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            var answer = new ApiResult
            {
                Result = new ResultChannels
                {
                    Results = new Collection<ResultItem>(entries.Skip(offset).Take(Math.Min(size, 1000)).ToList()),
                    QueryInfo = new QueryInfo { TotalResults = Math.Min(entries.Count, 10_000) },
                },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer)) };
        }
    }
}
