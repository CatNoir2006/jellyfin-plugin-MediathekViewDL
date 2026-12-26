using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Ard;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// Gets the pictures of the ARD Mediathek.
/// </summary>
public class ArdPictureClient : PictureClient
{
    // It enlarges them as far as one wants, but there is not more to see.
    private const int MaxWidth = 3840;
    private const int MaxPosterWidth = 1920;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArdPictureClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    public ArdPictureClient(HttpClient httpClient)
        : base(httpClient)
    {
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ArdPageUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    public override async Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken)
    {
        var page = await AskAsync<Page>($"https://api.ardmediathek.de/page-gateway/pages/ard/item/{Uri.EscapeDataString(programme)}?embedded=false&mcV6=true", cancellationToken).ConfigureAwait(false);
        var player = page?.Widgets is [var first, ..] ? first : null;
        var pictures = new List<Picture>();

        // A film is mostly in a collection with others, whose poster says nothing about it. If it stands alone, that is its own.
        if (player?.Show is { Id: { } id } show && (subject != PictureSubject.Programme || show.CoreAssetType == "SINGLE"))
        {
            var series = await AskAsync<Series>($"https://api.ardmediathek.de/page-gateway/pages/ard/grouping/{Uri.EscapeDataString(id)}?embedded=false", cancellationToken).ConfigureAwait(false);
            Add(series?.Images?.Poster, PictureKind.Poster, 3 / 4d);
            Add(series?.Images?.Square, PictureKind.Poster, 1);
            Add(series?.Images?.Titled ?? show.Image, PictureKind.Titled, 16 / 9d);
            Add(series?.Images?.Wide, PictureKind.Scene, 16 / 7d);
        }

        if (subject == PictureSubject.Programme)
        {
            Add(player?.Image, PictureKind.Scene, 16 / 9d);
        }

        return pictures;

        void Add(Image? image, PictureKind kind, double ratio)
        {
            if (image?.Src is { } address)
            {
                var width = Math.Min(ratio > 1 ? MaxWidth : MaxPosterWidth, (int)(maxSize * Math.Min(ratio, 1)));
                pictures.Add(new Picture(address.Replace("{width}", width.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), kind, width, (int)Math.Round(width / ratio)));
            }
        }
    }

    private sealed record Page(IReadOnlyList<Widget?>? Widgets);

    private sealed record Widget(Image? Image, Show? Show);

    private sealed record Show(string? Id, string? CoreAssetType, Image? Image);

    private sealed record Series(Images? Images);

    private sealed record Images(
        [property: JsonPropertyName("aspect3x4")] Image? Poster,
        [property: JsonPropertyName("aspect1x1")] Image? Square,
        [property: JsonPropertyName("aspect16x9")] Image? Titled,
        [property: JsonPropertyName("aspect16x7")] Image? Wide);

    private sealed record Image(string? Src);
}
