using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Kika;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// Gets the pictures of KiKA, which has some for each season, too.
/// </summary>
public class KikaPictureClient : PictureClient
{
    private const string Address = "https://www.kika.de/_next-api/proxy/v1/";

    // For others the server gives up.
    private static readonly int[] _widths = [320, 640, 960, 1280, 1600, 1920];

    /// <summary>
    /// Initializes a new instance of the <see cref="KikaPictureClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    public KikaPictureClient(HttpClient httpClient)
        : base(httpClient)
    {
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => KikaPageUrl.GetVideo(websiteUrl);

    /// <inheritdoc />
    public override async Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken)
    {
        var video = await AskAsync<Page>($"{Address}videos/{Uri.EscapeDataString(programme)}", cancellationToken).ConfigureAwait(false);
        if (subject == PictureSubject.Programme)
        {
            return Read(video?.TeaserImage, null, maxSize);
        }

        if (video?.Brand?.Id is not { } id)
        {
            return [];
        }

        var series = $"{Address}brands/{Uri.EscapeDataString(id)}";
        var pictures = new List<Picture>();
        if (subject == PictureSubject.Season)
        {
            var seasons = await AskAsync<Seasons>($"{series}/seasons", cancellationToken).ConfigureAwait(false);
            pictures = Read(seasons?.SeasonEntries?.FirstOrDefault(entry => int.TryParse(entry?.Number, out var number) && number == season)?.Image, null, maxSize);
        }

        var page = await AskAsync<Page>(series, cancellationToken).ConfigureAwait(false);
        pictures.AddRange(Read(page?.TeaserImage, page?.Logo, maxSize));
        return pictures;
    }

    private static List<Picture> Read(Image? image, Image? logo, int maxSize) => new[]
        {
            Create(image, "tportrait34", PictureKind.Poster, maxSize),
            Create(image, "tlarge169", PictureKind.Scene, maxSize),

            // Only as PNG, the others have a background.
            logo?.UrlSchemeExtended?.Format == "png" ? Create(logo, "original", PictureKind.Logo, maxSize) : null,
        }
        .OfType<Picture>()
        .ToList();

    private static Picture? Create(Image? image, string name, PictureKind kind, int maxSize)
    {
        if (image?.UrlSchemeExtended is not { Address: { } scheme, Format: { } format } || image.Variants?.FirstOrDefault(found => found?.ImageType == name) is not { Width: > 0, Height: > 0 } variant)
        {
            return null;
        }

        // The first one that has everything there is to see, if it is not too large.
        var allowed = _widths.Where(width => Math.Max(width, GetHeight(width)) <= maxSize).DefaultIfEmpty(_widths[0]).ToList();
        var size = allowed.Find(width => width >= variant.Width) is > 0 and var enough ? enough : allowed[^1];
        var url = scheme
            .Replace("**imageVariant**", name, StringComparison.Ordinal)
            .Replace("**width**", size.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("**format**", format, StringComparison.Ordinal);
        return new Picture($"https://www.kika.de{url}", kind, size, GetHeight(size));

        int GetHeight(int width) => (int)Math.Round((double)width * variant.Height / variant.Width);
    }

    private sealed record Page(Image? TeaserImage, Image? Logo, Brand? Brand);

    private sealed record Brand(string? Id);

    private sealed record Seasons(IReadOnlyList<Season?>? SeasonEntries);

    private sealed record Season([property: JsonPropertyName("season")] string? Number, Image? Image);

    private sealed record Image(Scheme? UrlSchemeExtended, IReadOnlyList<Variant?>? Variants);

    private sealed record Scheme([property: JsonPropertyName("scheme")] string? Address, string? Format);

    private sealed record Variant(string? ImageType, int Width, int Height);
}
