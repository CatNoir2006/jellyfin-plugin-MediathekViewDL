using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Zdf;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// Gets the pictures of the ZDF Mediathek. It has each of them in about thirty sizes.
/// </summary>
public class ZdfPictureClient : PictureClient
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ZdfPictureClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    public ZdfPictureClient(HttpClient httpClient)
        : base(httpClient)
    {
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ZdfPageUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    public override async Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken)
    {
        var page = await GetPageAsync(programme).ConfigureAwait(false);
        if (subject != PictureSubject.Programme)
        {
            page = Read<Document>(page?.Document)?.BrandId is { } series ? await GetPageAsync(series).ConfigureAwait(false) : null;
        }

        var document = Read<Document>(page?.Document);
        var scenes = ReadSizes(document?.TeaserBild, maxSize);
        var pictures = new List<Picture?>();

        // Only the pages of series and films have a second picture, mostly with their name. In 8:9 it is made as a poster, all others
        // that are higher than wide are only cut out, sometimes without anybody on them.
        if (document?.Type == "brand")
        {
            var titled = ReadSizes(document.Image, maxSize);
            pictures.Add(FindLargest(titled, 8, 9, PictureKind.Poster));
            pictures.Add(FindLargest(scenes, 3, 4, PictureKind.Poster));
            pictures.Add(FindLargest(titled, 16, 9, PictureKind.Titled));
        }

        pictures.Add(FindLargest(scenes, 16, 9, PictureKind.Scene));
        if (subject != PictureSubject.Programme)
        {
            pictures.Add(ReadSizes(Read<Header>(page?.StageHeader)?.Logo, maxSize).OrderByDescending(size => size.Width).Select(size => ToPicture(size, PictureKind.Logo)).FirstOrDefault());
        }

        return pictures.OfType<Picture>().ToList();

        Task<Page?> GetPageAsync(string id) => AskAsync<Page>($"https://zdf-prod-futura.zdf.de/mediathekV2/document/{Uri.EscapeDataString(id)}", cancellationToken);
    }

    private static Picture? FindLargest(List<Size> sizes, int width, int height, PictureKind kind) => sizes
        .Where(size => size.Width * height == size.Height * width)
        .OrderByDescending(size => size.Width)
        .Select(size => ToPicture(size, kind))
        .FirstOrDefault();

    private static Picture ToPicture(Size size, PictureKind kind) => new(size.Url!, kind, size.Width, size.Height);

    // Where there is nothing, the answer has an empty list in place of the object.
    private static T? Read<T>(JsonElement? element)
        where T : class => element is { ValueKind: JsonValueKind.Object } found ? found.Deserialize<T>(JsonSerializerOptions.Web) : null;

    // The small numbers are the same pictures once more, for other devices. Their size is not always right.
    private static List<Size> ReadSizes(JsonElement? pictures, int maxSize) => (Read<Dictionary<string, Size?>>(pictures) ?? [])
        .Where(pair => pair.Key.Length > 1 && pair.Value is { Url: not null })
        .Select(pair => pair.Value!)

        // Often not listed, but it is there.
        .SelectMany(size => size is { Width: 1920, Height: 1080 } ? new[] { size, new Size(size.Url!.Replace("1920x1080", "1280x720", StringComparison.Ordinal), 1280, 720) } : [size])
        .Where(size => Math.Max(size.Width, size.Height) <= maxSize)
        .ToList();

    private sealed record Page(JsonElement? Document, JsonElement? StageHeader);

    private sealed record Document(string? Type, string? BrandId, JsonElement? TeaserBild, JsonElement? Image);

    private sealed record Header(JsonElement? Logo);

    private sealed record Size(string? Url, int Width, int Height);
}
