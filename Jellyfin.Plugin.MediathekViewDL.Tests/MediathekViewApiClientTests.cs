using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediathekView.Api.External;
using MediathekView.Api.External.Models;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class MediathekViewApiClientTests
    {
        [Fact]
        public async Task SearchAsync_ShouldRetry_WhenApiReturns500()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var sequence = mockHttpMessageHandler
                .Protected()
                .SetupSequence<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                );

            // Fail twice with 500 Internal Server Error
            sequence.ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            sequence.ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            // Then succeed with 200 OK and valid JSON
            var validResponse = new ApiResult
            {
                Result = new ResultChannels
                {
                    Results = new Collection<ResultItem>(),
                    QueryInfo = new QueryInfo()
                }
            };
            var json = JsonSerializer.Serialize(validResponse);
            sequence.ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            // Verify that SendAsync was called 3 times (2 failures + 1 success)
            mockHttpMessageHandler.Protected().Verify(
                "SendAsync",
                Times.Exactly(3),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            );
        }

        [Fact]
        public async Task SearchAsync_ShouldPostJsonToQueryEndpoint_WhenCalled()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            HttpRequestMessage? capturedRequest = null;
            string? capturedBody = null;

            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    if (req.Content != null)
                    {
                        capturedBody = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }

                    var validResponse = new ApiResult
                    {
                        Result = new ResultChannels
                        {
                            Results = new Collection<ResultItem>(),
                            QueryInfo = new QueryInfo()
                        }
                    };
                    var json = JsonSerializer.Serialize(validResponse);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json)
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal(HttpMethod.Post, capturedRequest!.Method);
            Assert.Equal("https://mediathekviewweb.de/api/query", capturedRequest.RequestUri!.ToString());
            Assert.NotNull(capturedBody);
            using var parsed = JsonDocument.Parse(capturedBody!);
            Assert.True(parsed.RootElement.TryGetProperty("size", out _));
            Assert.True(parsed.RootElement.TryGetProperty("offset", out _));
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekApiException_WhenApiReturns400()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.BadRequest));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekApiException_WhenApiReturns404()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekApiException_WhenAllRetriesFailWith500()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekParsingException_WhenApiReturnsInvalidJson()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{not valid json")
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekParsingException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekParsingException_WhenResultIsNull()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{ \"result\": null }")
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekParsingException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task SearchAsync_ShouldSendConfiguredSize_WhenApiQueryHasSize()
        {
            // Arrange
            int? capturedSize = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    if (req.Content != null)
                    {
                        var body = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                        using var parsed = JsonDocument.Parse(body);
                        if (parsed.RootElement.TryGetProperty("size", out var sizeElement))
                        {
                            capturedSize = sizeElement.GetInt32();
                        }
                    }

                    var validResponse = new ApiResult
                    {
                        Result = new ResultChannels
                        {
                            Results = new Collection<ResultItem>(),
                            QueryInfo = new QueryInfo { TotalResults = 0 }
                        }
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(validResponse))
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { MaxSearchPages = 5 });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto { Size = 42 }, CancellationToken.None);

            // Assert
            Assert.Equal(42, capturedSize);
        }

        [Fact]
        public async Task SearchAsync_ShouldUseConfiguredApiBaseUrl_WhenSet()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    var validResponse = new ApiResult
                    {
                        Result = new ResultChannels
                        {
                            Results = new Collection<ResultItem>(),
                            QueryInfo = new QueryInfo()
                        }
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(validResponse))
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:8000/api/query", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task SearchAsync_ShouldUseDefaultApiBaseUrl_WhenConfiguredValueIsEmpty()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    var validResponse = new ApiResult
                    {
                        Result = new ResultChannels
                        {
                            Results = new Collection<ResultItem>(),
                            QueryInfo = new QueryInfo()
                        }
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(validResponse))
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "   ",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("https://mediathekviewweb.de/api/query", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task SearchAsync_ShouldThrowMediathekApiException_WhenApiBaseUrlIsInvalid()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "not a valid url",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.SearchAsync(new ApiQueryDto(), CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task SearchAsync_ShouldTrimTrailingSlash_WhenApiBaseUrlEndsWithSlash()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    var validResponse = new ApiResult
                    {
                        Result = new ResultChannels
                        {
                            Results = new Collection<ResultItem>(),
                            QueryInfo = new QueryInfo()
                        }
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(validResponse))
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000/",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:8000/api/query", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldCallStatsEndpoint_WhenServerRespondsCorrectly()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(MediathekViewApiClientOptions.ExpectedStatsResponse)
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.CheckConnectionAsync(null, CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:8000/stats", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldAcceptTrailingPeriod_WhenServerHttpBodyContainsOne()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(MediathekViewApiClientOptions.ExpectedStatsResponse + ".")
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.CheckConnectionAsync(null, CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:8000/stats", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldUseBaseUrlOverride_WhenProvided()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(MediathekViewApiClientOptions.ExpectedStatsResponse)
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "https://mediathekviewweb.de",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.CheckConnectionAsync("http://localhost:8000", CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:8000/stats", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldThrowMediathekApiException_WhenResponseBodyIsUnexpected()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("Hello world")
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Contains("Server is up and running", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldThrowMediathekApiException_WhenServerRespondsWithErrorStatusCode()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldThrowMediathekConnectionException_WhenServerIsNotReachable()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ThrowsAsync(new HttpRequestException("Connection refused"));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://localhost:8000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekConnectionException>(
                async () => await client.CheckConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldThrowMediathekApiException_WhenBaseUrlIsInvalid()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "not a valid url",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task GetZappChannelsAsync_ShouldUseConfiguredZappApiBaseUrl_WhenSet()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"kika\":{\"name\":\"KiKA\",\"streamUrl\":\"http://localhost:3000/stream\"}}")
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.GetZappChannelsAsync(CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:3000/v1/channelInfoList", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task GetZappChannelsAsync_ShouldTrimTrailingSlash_WhenZappApiBaseUrlEndsWithSlash()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{}")
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000/",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.GetZappChannelsAsync(CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:3000/v1/channelInfoList", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task GetZappChannelsAsync_ShouldThrowMediathekApiException_WhenZappApiBaseUrlIsInvalid()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "not a valid url",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.GetZappChannelsAsync(CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldCallChannelInfoListEndpoint_WhenServerRespondsParsableJson()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"kika\":{\"name\":\"KiKA\",\"streamUrl\":\"http://localhost:3000/stream\"}}")
                    };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "https://api.zapp.mediathekview.de",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act
            await client.CheckZappConnectionAsync("http://localhost:3000", CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal("http://localhost:3000/v1/channelInfoList", capturedRequest!.RequestUri!.ToString());
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldAcceptEmptyJson_WhenBodyIsParsable()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}")
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert (does not throw)
            await client.CheckZappConnectionAsync(null, CancellationToken.None);
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldThrowMediathekApiException_WhenResponseBodyIsNotParsable()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>not json</html>")
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckZappConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Contains("non-parsable", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldThrowMediathekApiException_WhenServerRespondsWithErrorStatusCode()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckZappConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldThrowMediathekConnectionException_WhenServerIsNotReachable()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ThrowsAsync(new HttpRequestException("Connection refused"));

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://localhost:3000",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekConnectionException>(
                async () => await client.CheckZappConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldThrowMediathekApiException_WhenZappApiBaseUrlIsInvalid()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "not a valid url",
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.CheckZappConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
        }

        [Fact]
        public async Task CheckConnectionAsync_ShouldThrowMediathekConnectionException_WhenServerDoesNotRespondWithinTimeout()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns((HttpRequestMessage _, CancellationToken ct) =>
                {
                    var tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled());
                    return tcs.Task;
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ApiBaseUrl = "http://192.168.1.1",
                ConnectionCheckTimeoutSeconds = 1,
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekConnectionException>(
                async () => await client.CheckConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Contains("did not respond within", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task CheckZappConnectionAsync_ShouldThrowMediathekConnectionException_WhenServerDoesNotRespondWithinTimeout()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns((HttpRequestMessage _, CancellationToken ct) =>
                {
                    var tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled());
                    return tcs.Task;
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var mockLogger = new Mock<ILogger<MediathekViewApiClient>>();
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions
            {
                ZappApiBaseUrl = "http://192.168.1.1",
                ConnectionCheckTimeoutSeconds = 1,
                MaxSearchPages = 5
            });

            var client = new MediathekViewApiClient(httpClient, mockLogger.Object, optionsMonitor);

            // Act + Assert
            var ex = await Assert.ThrowsAsync<MediathekConnectionException>(
                async () => await client.CheckZappConnectionAsync(null, CancellationToken.None).ConfigureAwait(false));
            Assert.Contains("did not respond within", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task GetEntryByIdAsync_ShouldPostIdArrayToEntriesEndpoint_AndRestoreId()
        {
            // Arrange
            HttpRequestMessage? capturedRequest = null;
            string? capturedBody = null;
            const string responseJson = "{\"result\":{\"results\":[{\"channel\":\"ARD\",\"topic\":\"Tatort\",\"title\":\"Zerrissen\","
                + "\"description\":\"Beschreibung\",\"timestamp\":1705864500,\"duration\":5400,\"size\":100,"
                + "\"url_website\":\"https://www.ardmediathek.de/video/abc\",\"url_subtitle\":\"\","
                + "\"url_video\":\"https://example.com/video.mp4\",\"url_video_low\":\"\",\"url_video_hd\":\"\"}]},\"err\":null}";

            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .Returns(async (HttpRequestMessage req, CancellationToken _) =>
                {
                    capturedRequest = req;
                    capturedBody = req.Content == null ? null : await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseJson) };
                });

            var httpClient = new HttpClient(mockHttpMessageHandler.Object);
            var optionsMonitor = new TestOptionsMonitor(new MediathekViewApiClientOptions { ApiBaseUrl = "https://mvw.example.com/" });
            var client = new MediathekViewApiClient(httpClient, new Mock<ILogger<MediathekViewApiClient>>().Object, optionsMonitor);

            // Act
            var result = await client.GetEntryByIdAsync("abc/123=", CancellationToken.None);

            // Assert
            Assert.NotNull(capturedRequest);
            Assert.Equal(HttpMethod.Post, capturedRequest!.Method);
            Assert.Equal("https://mvw.example.com/api/entries", capturedRequest.RequestUri!.ToString());
            Assert.Equal("[\"abc/123=\"]", capturedBody);
            Assert.NotNull(result);
            var version = Assert.Single(result.Versions);
            Assert.Equal("abc/123=", version.Id);
            Assert.Equal("Tatort", version.Topic);
            Assert.Equal("Zerrissen", version.Title);
            Assert.Equal("ARD", version.Channel);
            Assert.Equal("https://www.ardmediathek.de/video/abc", version.WebsiteUrl);
            Assert.Equal(TimeSpan.FromSeconds(5400), version.Duration);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1705864500), version.Timestamp);
            Assert.Equal("https://example.com/video.mp4", Assert.Single(version.VideoUrls).Url);
        }

        [Fact]
        public async Task GetEntryByIdAsync_ShouldReturnNull_WhenApiDoesNotKnowTheId()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"result\":{\"results\":[]},\"err\":null}")
                });

            var client = new MediathekViewApiClient(
                new HttpClient(mockHttpMessageHandler.Object),
                new Mock<ILogger<MediathekViewApiClient>>().Object,
                new TestOptionsMonitor(new MediathekViewApiClientOptions()));

            // Act
            var result = await client.GetEntryByIdAsync("unknown", CancellationToken.None);

            // Assert
            Assert.Null(result);
        }

        [Fact]
        public async Task GetEntryByIdAsync_ShouldNotCallApi_WhenIdIsEmpty()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            var client = new MediathekViewApiClient(
                new HttpClient(mockHttpMessageHandler.Object),
                new Mock<ILogger<MediathekViewApiClient>>().Object,
                new TestOptionsMonitor(new MediathekViewApiClientOptions()));

            // Act
            var result = await client.GetEntryByIdAsync(" ", CancellationToken.None);

            // Assert
            Assert.Null(result);
            mockHttpMessageHandler.Protected().Verify(
                "SendAsync",
                Times.Never(),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        public async Task GetEntryByIdAsync_ShouldThrowMediathekApiException_WhenApiReturns400()
        {
            // Arrange
            var mockHttpMessageHandler = new Mock<HttpMessageHandler>();
            mockHttpMessageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.BadRequest));

            var client = new MediathekViewApiClient(
                new HttpClient(mockHttpMessageHandler.Object),
                new Mock<ILogger<MediathekViewApiClient>>().Object,
                new TestOptionsMonitor(new MediathekViewApiClientOptions()));

            // Act + Assert
            await Assert.ThrowsAsync<MediathekApiException>(
                async () => await client.GetEntryByIdAsync("abc", CancellationToken.None).ConfigureAwait(false));
        }

        [Theory]
        [InlineData("\"\"", 0)] // livestream
        [InlineData("null", 0)]
        [InlineData("\"5400\"", 5400)]
        [InlineData("5400", 5400)]
        public async Task SearchAsync_ShouldReturnAllEntries_WhateverTheDurationOfOneIs(string duration, int expectedSeconds)
        {
            // Arrange: as the API sends it
            var json = """
                {"err":null,"result":{"results":[
                    {"id":"live","channel":"WDR","topic":"Sport im Westen","title":"VfL Gummersbach gegen Füchse Berlin","description":"","timestamp":1797965100,"duration":DURATION,"size":null,"url_website":"https://www.ardmediathek.de/video/1","url_subtitle":"","url_video":"https://example.org/live.m3u8","url_video_low":"","url_video_hd":""},
                    {"id":"film","channel":"WDR","topic":"Sport im Westen","title":"Die Reportage","description":"","timestamp":1797965100,"duration":1800,"size":1,"url_website":"https://www.ardmediathek.de/video/2","url_subtitle":"","url_video":"https://example.org/film.mp4","url_video_low":"","url_video_hd":""}
                ],"queryInfo":{"filmlisteTimestamp":0,"searchEngineTime":"1","resultCount":2,"totalResults":2,"totalRelation":"eq","totalEntries":2}}}
                """.Replace("DURATION", duration, StringComparison.Ordinal);
            var handler = new Mock<HttpMessageHandler>();
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            var client = new MediathekViewApiClient(
                new HttpClient(handler.Object),
                Mock.Of<ILogger<MediathekViewApiClient>>(),
                new TestOptionsMonitor(new MediathekViewApiClientOptions()));

            // Act
            var result = await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            var versions = result.Groups.SelectMany(g => g.Versions).ToList();
            Assert.Equal(["live", "film"], versions.Select(v => v.Id));
            Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), versions[0].Duration);
            Assert.Equal(TimeSpan.FromSeconds(1800), versions[1].Duration);
        }

        [Theory]
        [InlineData("http://tvdlzdf-a.akamaihd.net/de/tivi/video%201.mp4?a=b", false, "https://tvdlzdf-a.akamaihd.net/de/tivi/video%201.mp4?a=b")]
        [InlineData("http://example.org:80/video.mp4", false, "https://example.org/video.mp4")]
        [InlineData("http://example.org:8080/video.mp4", false, "https://example.org:8080/video.mp4")]
        [InlineData("https://example.org/video.mp4", false, "https://example.org/video.mp4")]
        [InlineData("http://tvdlzdf-a.akamaihd.net/de/tivi/video.mp4", true, "http://tvdlzdf-a.akamaihd.net/de/tivi/video.mp4")]
        public async Task SearchAsync_ShouldReturnAWorkingHttpsAddress(string url, bool allowHttp, string expected)
        {
            // Arrange
            var response = new ApiResult
            {
                Result = new ResultChannels
                {
                    Results = [new ResultItem { Id = "1", Channel = "KiKA", Topic = "H2O", Title = "H2O", UrlVideo = url, UrlVideoLow = url, UrlVideoHd = url }],
                    QueryInfo = new QueryInfo(),
                },
            };
            var handler = new Mock<HttpMessageHandler>();
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) });
            var client = new MediathekViewApiClient(
                new HttpClient(handler.Object),
                Mock.Of<ILogger<MediathekViewApiClient>>(),
                new TestOptionsMonitor(new MediathekViewApiClientOptions { AllowHttp = allowHttp }));

            // Act
            var result = await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.Equal([expected, expected, expected], Assert.Single(Assert.Single(result.Groups).Versions).VideoUrls.Select(v => v.Url));
        }

        [Fact]
        public async Task SearchAsync_ShouldReturnAGroupWithOneVersionPerEntry_WithoutInventingData()
        {
            // Arrange: MediathekView lists the versions of an episode as separate entries
            var client = CreateClient(CreateEntry("1", "Zerrissen (S02/E05)"), CreateEntry("2", "Zerrissen (S02/E05) (Audiodeskription)"));

            // Act
            var result = await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            Assert.Equal(["1", "2"], result.Groups.Select(g => Assert.Single(g.Versions).Id));
            Assert.All(result.Groups, group =>
            {
                Assert.Null(group.GroupId);
                Assert.Null(group.SeasonNumber);
                Assert.Null(group.EpisodeNumber);
                Assert.Null(group.Type);
                Assert.Empty(group.Tags);
                var version = Assert.Single(group.Versions);
                Assert.Null(version.Language);
                Assert.Null(version.HasAudiodescription);
                Assert.Null(version.HasSignLanguage);
                Assert.Null(version.HasClearLanguage);
            });
        }

        [Theory]
        [InlineData(QueryFieldType.Title, "audiodeskription", "1,3,4")]
        [InlineData(QueryFieldType.Topic, "Tatort", "3")]
        [InlineData(QueryFieldType.Description, "Wiederholung", "1,2,3")]
        [InlineData(QueryFieldType.Channel, "NDR", "1,2,4")]
        [InlineData(QueryFieldType.Title, " ", "1,2,3,4")]
        public async Task SearchAsync_ShouldLeaveOutExcludedEntries(QueryFieldType field, string excluded, string expectedIds)
        {
            // Arrange
            var client = CreateClient(
                CreateEntry("1", "Zerrissen"),
                CreateEntry("2", "Zerrissen (Audiodeskription)"),
                CreateEntry("3", "Watt", topic: "Doku", channel: "NDR"),
                CreateEntry("4", "Schutzlos", description: "Eine Wiederholung."));
            var query = new ApiQueryDto { Queries = [new QueryFieldsDto { Query = excluded, Fields = [field], IsExclude = true }] };

            // Act
            var result = await client.SearchAsync(query, CancellationToken.None);

            // Assert
            Assert.Equal(expectedIds, string.Join(',', result.Groups.SelectMany(g => g.Versions).Select(v => v.Id)));
        }

        [Theory]
        [InlineData(null, null, "1,2,3")]
        [InlineData(200, null, "2,3")]
        [InlineData(null, 200, "1,2")]
        [InlineData(101, 299, "2")]
        [InlineData(301, null, "")]
        public async Task SearchAsync_ShouldLeaveOutEntriesOutsideTheDateRange(int? min, int? max, string expectedIds)
        {
            // Arrange: both limits are inclusive
            var client = CreateClient(CreateEntry("1", "A", timestamp: 100), CreateEntry("2", "B", timestamp: 200), CreateEntry("3", "C", timestamp: 300));
            var query = new ApiQueryDto
            {
                MinBroadcastDate = min is { } from ? DateTimeOffset.FromUnixTimeSeconds(from) : null,
                MaxBroadcastDate = max is { } to ? DateTimeOffset.FromUnixTimeSeconds(to) : null,
            };

            // Act
            var result = await client.SearchAsync(query, CancellationToken.None);

            // Assert
            Assert.Equal(expectedIds, string.Join(',', result.Groups.SelectMany(g => g.Versions).Select(v => v.Id)));
        }

        [Fact]
        public async Task SearchAsync_ShouldAddTheStreamSizes_WhenConfigured()
        {
            // Arrange: the size of one stream cannot be determined
            var response = new ApiResult { Result = new ResultChannels { Results = [CreateEntry("1", "A"), CreateEntry("2", "B")], QueryInfo = new QueryInfo() } };
            var handler = new Mock<HttpMessageHandler>();
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                {
                    if (request.Method == HttpMethod.Post)
                    {
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) };
                    }

                    var isKnown = request.RequestUri!.ToString().Contains("1.mp4", StringComparison.Ordinal);
                    return new HttpResponseMessage(isKnown ? HttpStatusCode.OK : HttpStatusCode.NotFound) { Content = new StringContent("4711") };
                });
            var client = new MediathekViewApiClient(
                new HttpClient(handler.Object),
                Mock.Of<ILogger<MediathekViewApiClient>>(),
                new TestOptionsMonitor(new MediathekViewApiClientOptions { FetchStreamSizes = true }));

            // Act
            var result = await client.SearchAsync(new ApiQueryDto(), CancellationToken.None);

            // Assert
            var sizes = result.Groups.SelectMany(g => g.Versions).Select(v => (v.Id, Assert.Single(v.VideoUrls).Size));
            Assert.Equal([("1", 4711L), ("2", (long?)null)], sizes);
        }

        private static ResultItem CreateEntry(string id, string title, string topic = "Tatort", string channel = "ARD", string description = "", long timestamp = 100) => new()
        {
            Id = id,
            Channel = channel,
            Topic = topic,
            Title = title,
            Description = description,
            Timestamp = timestamp,
            UrlVideo = $"https://example.org/{id}.mp4",
        };

        private static MediathekViewApiClient CreateClient(params ResultItem[] entries)
        {
            var response = new ApiResult { Result = new ResultChannels { Results = [.. entries], QueryInfo = new QueryInfo() } };
            var handler = new Mock<HttpMessageHandler>();
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) });
            return new MediathekViewApiClient(
                new HttpClient(handler.Object),
                Mock.Of<ILogger<MediathekViewApiClient>>(),
                new TestOptionsMonitor(new MediathekViewApiClientOptions()));
        }

        private sealed class TestOptionsMonitor : IOptionsMonitor<MediathekViewApiClientOptions>
        {
            private readonly MediathekViewApiClientOptions _options;

            public TestOptionsMonitor(MediathekViewApiClientOptions options)
            {
                _options = options;
            }

            public MediathekViewApiClientOptions CurrentValue => _options;

            public MediathekViewApiClientOptions Get(string? name) => _options;

            public IDisposable? OnChange(Action<MediathekViewApiClientOptions, string?> listener) => null;
        }
    }
}
