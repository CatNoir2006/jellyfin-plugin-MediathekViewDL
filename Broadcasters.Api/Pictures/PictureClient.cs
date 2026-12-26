using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// What all clients for pictures have in common.
/// </summary>
public abstract class PictureClient : IPictureClient
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="PictureClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    protected PictureClient(HttpClient httpClient) => _httpClient = httpClient;

    /// <summary>
    /// Gets how long one request may take.
    /// </summary>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    public abstract string? GetProgramme(string? websiteUrl);

    /// <inheritdoc />
    public abstract Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the broadcaster.
    /// </summary>
    /// <typeparam name="T">What it answers.</typeparam>
    /// <param name="url">The address.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The answer, or null if the page does not exist.</returns>
    /// <exception cref="HttpRequestException">There was none that can be read.</exception>
    protected async Task<T?> AskAsync<T>(string url, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await _httpClient.GetAsync(new Uri(url), timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is JsonException or OperationCanceledException)
        {
            throw new HttpRequestException($"No answer from '{url}'.", ex);
        }
    }
}
