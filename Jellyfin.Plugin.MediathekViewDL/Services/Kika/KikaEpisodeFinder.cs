using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Broadcasters.Api.Ard;
using Broadcasters.Api.Kika;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Kika;

/// <summary>
/// Gets season and episode from KiKA, whose entries in MediathekView have neither.
/// </summary>
/// <remarks>
/// Most series count their episodes through all seasons: "149. Böller-Alarm" is S12E06. How many came before a season is the same
/// for all of its episodes, so one that is known is enough. The entries themselves stay as they are. If it is not certain, they get
/// no number at all: a wrong one would take the place of another episode.
/// </remarks>
public class KikaEpisodeFinder : VersionFinder<KikaNumber>
{
    // Each one is a request. If these few have no season and episode at their broadcaster, the others have none either.
    private const int MaxReferences = 4;

    private const int MaxResults = 50;

    // It never changes, but later KiKA might not list what it was found with any more.
    private static readonly TimeSpan _lifetime = TimeSpan.FromDays(30);

    // The next episode can be the one that was missing.
    private static readonly TimeSpan _lifetimeOfUnknown = TimeSpan.FromHours(1);

    // Without it, every video of a season would ask for the same at once.
    private static readonly SemaphoreSlim _oneAtATime = new(1);

    private readonly IKikaClient _kikaClient;
    private readonly IArdClient _ardClient;
    private readonly IMediathekViewApiClient _apiClient;
    private readonly IVideoParser _videoParser;
    private readonly IMemoryCache _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="KikaEpisodeFinder"/> class.
    /// </summary>
    /// <param name="kikaClient">The client for KiKA.</param>
    /// <param name="ardClient">The client for the ARD, where a part of the videos comes from.</param>
    /// <param name="apiClient">The client for MediathekView, which lists those of the ZDF with season and episode.</param>
    /// <param name="videoParser">Reads season and episode from a title.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart.</param>
    public KikaEpisodeFinder(IKikaClient kikaClient, IArdClient ardClient, IMediathekViewApiClient apiClient, IVideoParser videoParser, IMemoryCache cache, ILogger<KikaEpisodeFinder> logger, TimeProvider? timeProvider = null, IOutageLog? outages = null)
        : base(cache, logger, timeProvider, outages)
    {
        _kikaClient = kikaClient;
        _ardClient = ardClient;
        _apiClient = apiClient;
        _videoParser = videoParser;
        _cache = cache;
    }

    /// <inheritdoc />
    public override string Broadcaster => "KiKA";

    /// <inheritdoc />
    protected override string IdPrefix => "kika:";

    /// <inheritdoc />
    protected override int MaxProgrammes => 1000;

    /// <inheritdoc />
    public override bool IsWanted(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SearchKikaSeasons == true;
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => KikaPageUrl.GetVideo(websiteUrl);

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<KikaNumber>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken)
    {
        if (await _kikaClient.GetEpisodeAsync(programme, cancellationToken).ConfigureAwait(false) is not { } episode)
        {
            return null;
        }

        // A season like 500 is only a way to sort something else.
        if (episode is not { Season: > 0 and < 100 and var season, Number: > 0 and var number })
        {
            return [];
        }

        if (season == 1)
        {
            return [new KikaNumber(season, number)];
        }

        var (isAnswered, before) = await GetEpisodesBeforeAsync(episode, season, cancellationToken).ConfigureAwait(false);
        return !isAnswered ? null : before < number ? [new KikaNumber(season, number - before.Value)] : [];
    }

    /// <inheritdoc />
    protected override IEnumerable<ResultGroupDto> CreateGroups(string programme, IReadOnlyDictionary<string, IReadOnlyList<KikaNumber>> answers, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(answers);

        var number = answers[programme][0];
        yield return new ResultGroupDto { Type = ResultGroupType.Episode, SeasonNumber = number.Season, EpisodeNumber = number.Episode, Versions = listed };
    }

    /// <summary>
    /// Finds out how many episodes KiKA counts before a season.
    /// </summary>
    private async Task<(bool IsAnswered, int? Before)> GetEpisodesBeforeAsync(KikaEpisode episode, int season, CancellationToken cancellationToken)
    {
        if (episode.Series is not { } series)
        {
            return (true, null);
        }

        var key = $"MediathekViewDL.kika-season:{series}:{season}";
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(key, out int? known))
            {
                return (true, known);
            }

            if (await _kikaClient.GetSeasonsAsync(series, [season - 1, season], cancellationToken).ConfigureAwait(false) is not { Episodes: var listed } answer)
            {
                return (false, null);
            }

            var episodes = listed.Where(other => other.Season == season).Prepend(episode).ToList();
            var (first, last) = (episodes.Min(other => other.Number > 0 ? other.Number : null)!.Value, listed.Where(other => other.Season == season - 1).Max(other => other.Number) ?? 0);

            // The season before counts from 1 itself, so this one does, too.
            var startsAnew = season > 2 && listed.Any(other => other.Season == season - 1 && other.Number == 1);
            int? before = null;
            var isAnswered = true;
            if (first == 1)
            {
                before = 0;
            }
            else if (first == last + 1 && !startsAnew)
            {
                // Both are listed, the last one before and the first one of this season, so nothing is missing in between. Only if both
                // seasons counted from 1 and just the right episodes were gone, it would be another one.
                before = last;
            }
            else if (first > last && !startsAnew)
            {
                // There is at least one episode in each season before. A number at the other broadcaster can count through, too.
                foreach (var other in episodes.Where(other => other is { Reference: not null, Number: > 0 }).Take(MaxReferences))
                {
                    var (isKnown, found) = await GetNumberAtReferenceAsync(other, season, answer.Title, cancellationToken).ConfigureAwait(false);
                    isAnswered &= isKnown;
                    if (other.Number - found is { } difference && difference >= Math.Max(last, season - 1) && difference < first)
                    {
                        before = difference;
                        break;
                    }
                }
            }

            if (before is null && !isAnswered)
            {
                return (false, null);
            }

            return (true, _cache.Set(key, before, before is null ? _lifetimeOfUnknown : _lifetime));
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    // "Löwenzahn" is "Löwenzahn mit Fritz Fuchs" at the ZDF.
    private static bool IsSameSeries(string first, string second)
    {
        var (one, other) = (first.Trim(), second.Trim());
        return one.Length > 0 && other.Length > 0 && (one.Contains(other, StringComparison.OrdinalIgnoreCase) || other.Contains(one, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Gets the number of an episode within its season from the broadcaster it comes from.
    /// </summary>
    private async Task<(bool IsAnswered, int? Number)> GetNumberAtReferenceAsync(KikaEpisode episode, int season, string series, CancellationToken cancellationToken)
    {
        if (episode.Reference is { ArdProgramme: { } programme })
        {
            try
            {
                var answer = await _ardClient.GetProgrammeAsync(programme, cancellationToken).ConfigureAwait(false);
                return (answer is not null, ReadNumber(answer?.Title));
            }
            catch (Exception ex) when (ex is BroadcasterBusyException or AgeRestrictionException)
            {
                // It is not KiKA that wants to be left alone.
                return (false, null);
            }
        }

        // The ZDF only answers those with a key. But MediathekView has the same episode under its channels, with season and episode.
        var name = GetName(episode.Title);
        var query = new ApiQueryDto { Size = MaxResults, FillPage = false, Queries = { new QueryFieldsDto { Fields = { QueryFieldType.Title }, Query = name } } };
        try
        {
            var result = await _apiClient.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            return (true, result.Groups
                .SelectMany(group => group.Versions)
                .Where(entry => entry.Channel.StartsWith("ZDF", StringComparison.OrdinalIgnoreCase) && IsSameSeries(entry.Topic, series) && string.Equals(GetName(entry.Title, entry.Topic), name, StringComparison.OrdinalIgnoreCase))
                .Select(entry => ReadNumber(entry.Title))
                .FirstOrDefault(number => number is not null));
        }
        catch (MediathekException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (false, null);
        }

        // Another season is another way to count, "S2024/E12".
        int? ReadNumber(string? title) => title is not null && _videoParser.ParseVideoInfo(null, title) is { } info && info.SeasonNumber == season ? info.EpisodeNumber : null;

        string GetName(string title, string? topic = null) => _videoParser.ParseVideoInfo(topic, title)?.Title ?? title;
    }
}
