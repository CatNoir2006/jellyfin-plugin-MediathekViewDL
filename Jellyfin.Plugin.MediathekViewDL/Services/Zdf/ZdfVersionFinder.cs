using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Broadcasters.Api.Zdf;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Zdf;

/// <summary>
/// Gets the versions of programmes from the ZDF Mediathek, also for 3sat as far as the ZDF knows its pages.
/// </summary>
/// <remarks>
/// The address of the version with sign language needs a key, so only MediathekView has it. It stays in the group. Trailers have no
/// page of their own, and stay as they are, too.
/// </remarks>
public partial class ZdfVersionFinder : ProgrammeVersionFinder
{
    private readonly IZdfClient _zdfClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZdfVersionFinder"/> class.
    /// </summary>
    /// <param name="zdfClient">The client for the ZDF.</param>
    /// <param name="videoParser">Reads from the title which version an entry of MediathekView is.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart.</param>
    public ZdfVersionFinder(IZdfClient zdfClient, IVideoParser videoParser, IMemoryCache cache, ILogger<ZdfVersionFinder> logger, TimeProvider? timeProvider = null, IOutageLog? outages = null)
        : base(videoParser, cache, logger, timeProvider, outages) => _zdfClient = zdfClient;

    /// <inheritdoc />
    public override string Broadcaster => "ZDF";

    /// <inheritdoc />
    protected override string IdPrefix => "zdf:";

    /// <summary>
    /// Gets a value indicating whether the subtitles of the broadcaster count more. They can move to another folder, and then the
    /// address in MediathekView leads nowhere.
    /// </summary>
    protected override bool HasBetterSubtitles => true;

    /// <inheritdoc />
    public override bool IsWanted(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SearchZdfVersions == true;
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ZdfPageUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<BroadcasterProgramme>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken) =>
        await _zdfClient.GetProgrammeAsync(programme, cancellationToken).ConfigureAwait(false) switch
        {
            null => null,
            { Versions.Count: 0 } => [],
            var answer => [answer],
        };

    /// <inheritdoc />
    protected override (BroadcasterProgramme Answer, IReadOnlyList<ResultItemDto> Others) Adapt(BroadcasterProgramme answer, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(listed);

        // A page can have another video each month, and one of 3sat the name of one of the ZDF. So the file has to be the same, or
        // the title at least: sign language often has a file of another name.
        var names = answer.Versions.SelectMany(version => version.VideoUrls).Select(video => VideoFile().Match(video.Url).Groups["name"].Value).ToHashSet();
        var titles = listed.Where(entry => GetFiles(entry).Any(file => names.Contains(SignLanguage().Replace(file.Name, string.Empty)))).Select(GetTitle).ToHashSet();
        var others = listed.Where(entry => !titles.Contains(GetTitle(entry))).ToList();

        // The app names other files than MediathekView, of the same quality. With the same address it is clear which version an entry
        // is, whatever its title says, and all versions have those files, too.
        var formats = listed
            .SelectMany(GetFiles)
            .Where(file => names.Contains(file.Name))
            .GroupBy(file => file.Quality, file => file.Format)
            .ToDictionary(format => format.Key, format => format.First());

        // Its titles have season and episode, unlike those of the app.
        var adapted = answer with
        {
            Title = titles.FirstOrDefault() ?? answer.Title,
            Versions = answer.Versions
                .Select(version => version with { VideoUrls = version.VideoUrls.Select(video => formats.TryGetValue(video.Quality, out var format) ? video with { Url = VideoFormat().Replace(video.Url, format) } : video).ToList() })
                .ToList(),
        };
        return (adapted, others);
    }

    private static IEnumerable<(string Name, string Format, int Quality)> GetFiles(ResultItemDto entry) =>
        entry.VideoUrls.Select(video => (File: VideoFile().Match(video.Url), video.Quality)).Where(video => video.File.Success).Select(video => (video.File.Groups["name"].Value, video.File.Groups["format"].Value, video.Quality));

    private static string GetTitle(ResultItemDto entry) => VersionInTitle().Replace(entry.Title, string.Empty);

    // ".../261122_2300_sendung_iwt/1/261122_2300_sendung_iwt_a3a4_6660k_p37v17.mp4": the name, the soundtrack if there are several, and the format
    [GeneratedRegex(@"/(?<name>[^/]+?)(?:_a\da\d)?_(?<format>\d+k_p\d+v\d+)\.mp4$")]
    private static partial Regex VideoFile();

    [GeneratedRegex(@"\d+k_p\d+v\d+(?=\.mp4$)")]
    private static partial Regex VideoFormat();

    [GeneratedRegex("_dgs$")]
    private static partial Regex SignLanguage();

    // "Freier Fall (S02/E06)(swe)", "Zwerg Nase (Audiodeskription) (Gebärdensprache)"
    [GeneratedRegex(@"(?:\s*\((?:Audiodeskription|Hörfassung|Gebärdensprache|Originalversion|Englisch|Französisch|[a-z]{3})\))+\s*$")]
    private static partial Regex VersionInTitle();
}
