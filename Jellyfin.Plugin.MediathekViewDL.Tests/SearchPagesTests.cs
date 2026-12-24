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

    // 35 entries, only every fifth is not from "ARTE.FR"
    public SearchPagesTests() => _client = new MediathekViewApiClient(
        new HttpClient(new Server(_requestedOffsets, Enumerable.Range(0, 35).Select(CreateEntry).ToList())),
        Mock.Of<ILogger<MediathekViewApiClient>>(),
        Mock.Of<IOptionsMonitor<MediathekViewApiClientOptions>>(monitor => monitor.CurrentValue == new MediathekViewApiClientOptions { MaxSearchPages = 3 }));

    [Theory]
    [InlineData(4, new[] { 0, 10, 20, 30 }, new[] { "0", "5", "10", "15", "20", "25", "30" })]
    [InlineData(2, new[] { 0, 10 }, new[] { "0", "5", "10", "15" })]
    public async Task GetEligibleItemsAsync_ShouldLoadEveryPageOnce_WhenAChannelIsExcluded(int maxPages, int[] expectedOffsets, string[] expectedIds)
    {
        // Arrange
        _configuration.Search = _configuration.Search with { MaxPages = maxPages };
        var processor = SubscriptionProcessorFactory.Create(
            _client,
            new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService()),
            Mock.Of<IConfigurationProvider>(provider => provider.Configuration == _configuration && provider.ConfigurationOrNull == _configuration));
        var subscription = new Subscription { Name = "Beforeigners", Search = new SearchSettings { Criteria = [_withoutFrench] } };

        // Act
        var versions = await processor.GetEligibleItemsAsync(subscription, CancellationToken.None).ToListAsync();

        // Assert
        Assert.Equal(expectedOffsets, _requestedOffsets);
        Assert.Equal(expectedIds, versions.Select(version => version.Entry.Id));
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

    private static readonly QueryFieldsDto _withoutFrench = new() { Query = "ARTE.FR", Fields = [QueryFieldType.Channel], IsExclude = true };

    private static ResultItem CreateEntry(int number) => new()
    {
        Id = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Channel = number % 5 == 0 ? "ARTE.DE" : "ARTE.FR",
        Topic = "Serien",
        Title = $"Beforeigners {number}",
        UrlVideo = $"https://example.org/{number}.mp4",
    };

    private sealed class Server(List<int> requestedOffsets, List<ResultItem> entries) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!;
            var offset = (int)query["offset"]!;
            requestedOffsets.Add(offset);
            var answer = new ApiResult
            {
                Result = new ResultChannels
                {
                    Results = new Collection<ResultItem>(entries.Skip(offset).Take((int)query["size"]!).ToList()),
                    QueryInfo = new QueryInfo { TotalResults = entries.Count },
                },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer)) };
        }
    }
}
