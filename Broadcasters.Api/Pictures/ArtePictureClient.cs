using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Arte;

namespace Broadcasters.Api.Pictures;

/// <summary>
/// Gets the pictures of arte. Its player only names the one of the programme itself.
/// </summary>
public partial class ArtePictureClient : PictureClient
{
    // Others are refused.
    private static readonly (int Width, int Height)[] _sizes = [(3840, 2160), (1920, 1080), (1280, 720), (940, 530)];

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtePictureClient"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    public ArtePictureClient(HttpClient httpClient)
        : base(httpClient)
    {
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ArteEpisodeUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    public override async Task<IReadOnlyList<Picture>> GetPicturesAsync(string programme, PictureSubject subject, int? season, int maxSize, CancellationToken cancellationToken)
    {
        if (subject != PictureSubject.Programme)
        {
            return [];
        }

        var answer = await AskAsync<Answer>($"https://api.arte.tv/api/player/v2/config/de/{Uri.EscapeDataString(programme)}", cancellationToken).ConfigureAwait(false);
        var (width, height) = _sizes.FirstOrDefault(size => size.Width <= maxSize, _sizes[^1]);
        return (answer?.Data?.Attributes?.Metadata?.Images ?? [])
            .Where(image => image?.Url is not null && Size().IsMatch(image.Url))
            .Select(image => new Picture(Size().Replace(image!.Url!, $"/{width}x{height}"), PictureKind.Scene, width, height))
            .ToList();
    }

    [GeneratedRegex(@"/\d+x\d+$")]
    private static partial Regex Size();

    private sealed record Answer(Data? Data);

    private sealed record Data(Attributes? Attributes);

    private sealed record Attributes(Metadata? Metadata);

    private sealed record Metadata(IReadOnlyList<Image?>? Images);

    private sealed record Image(string? Url);
}
