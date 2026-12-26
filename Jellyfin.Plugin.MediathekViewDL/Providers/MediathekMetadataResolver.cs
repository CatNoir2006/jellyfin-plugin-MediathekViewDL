using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FuzzySharp;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Default implementation of <see cref="IMediathekMetadataResolver"/>.
/// </summary>
public sealed partial class MediathekMetadataResolver : IMediathekMetadataResolver, IDisposable
{
    /// <summary>
    /// The minimum title similarity (0-100) for a search result to be accepted without matching season/episode numbers.
    /// </summary>
    internal const int MinTitleScore = 85;

    /// <summary>
    /// The minimum topic similarity (0-100) for a search result to belong to the searched topic.
    /// </summary>
    internal const int MinTopicScore = 90;

    /// <summary>
    /// How many episodes are asked for the pictures of their series at most.
    /// </summary>
    internal const int MaxPages = 5;

    private const int SearchPageSize = 50;
    private const int MaxHistoryEntriesForSeries = 5;
    private const int MaxEmbeddedFilesForSeries = 5;
    private const int MaxCacheEntries = 500;

    private static readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(30);

    private readonly IMediathekViewApiClient _apiClient;
    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IEmbeddedMetadataReader _embeddedMetadataReader;
    private readonly IVideoParser _videoParser;
    private readonly ILogger<MediathekMetadataResolver> _logger;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxCacheEntries });

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekMetadataResolver"/> class.
    /// </summary>
    /// <param name="apiClient">The MediathekViewWeb API client.</param>
    /// <param name="historyRepository">The download history repository.</param>
    /// <param name="embeddedMetadataReader">The reader for embedded metadata.</param>
    /// <param name="videoParser">The video parser.</param>
    /// <param name="logger">The logger.</param>
    public MediathekMetadataResolver(
        IMediathekViewApiClient apiClient,
        IDownloadHistoryRepository historyRepository,
        IEmbeddedMetadataReader embeddedMetadataReader,
        IVideoParser videoParser,
        ILogger<MediathekMetadataResolver> logger)
    {
        _apiClient = apiClient;
        _historyRepository = historyRepository;
        _embeddedMetadataReader = embeddedMetadataReader;
        _videoParser = videoParser;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MediathekItemMetadata?> ResolveItemAsync(MediathekItemLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        // 1. What the download made of the item, stored in the file. Reading the original title again could come to
        // another result, because it does not know the settings of the subscription.
        var embedded = await _embeddedMetadataReader.ReadAsync(lookup.Path, cancellationToken).ConfigureAwait(false);
        var historyId = await GetHistoryIdAsync(lookup).ConfigureAwait(false);
        var providerId = GetProviderId(lookup);
        if (HasStoredResult(embedded) && !await IsAssignedToAnotherAsync(embedded, historyId, providerId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("Resolved {Path} from the result stored in the file", lookup.Path);
            return FromEmbedded(embedded);
        }

        // 2. ID from the download history (by file path) or from the item's provider IDs, looked up via the API.
        var triedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in new[] { historyId, providerId })
        {
            if (id is null || !triedIds.Add(id))
            {
                continue;
            }

            var entry = await GetEntryAsync(id, cancellationToken).ConfigureAwait(false);
            if (entry is not null)
            {
                _logger.LogDebug("Resolved {Path} via MediathekViewWeb ID {Id}", lookup.Path, id);
                return FromApi(entry, MediathekMetadataSource.ApiById);
            }
        }

        // 3. Metadata embedded by an older plugin version, or the stored result after all.
        if (embedded is not null)
        {
            // Files downloaded with older plugin versions lack channel/date: try to complete them via the API.
            if (!HasStoredResult(embedded) && embedded.Timestamp is null && !string.IsNullOrWhiteSpace(embedded.Id) && triedIds.Add(embedded.Id))
            {
                var entry = await GetEntryAsync(embedded.Id, cancellationToken).ConfigureAwait(false);
                if (entry is not null)
                {
                    _logger.LogDebug("Resolved {Path} via the ID of the embedded metadata", lookup.Path);
                    return FromApi(entry, MediathekMetadataSource.ApiById);
                }
            }

            _logger.LogDebug("Resolved {Path} from the embedded metadata", lookup.Path);
            return FromEmbedded(embedded);
        }

        // 4. Search.
        if (!lookup.AllowSearch)
        {
            return null;
        }

        var results = await SearchItemsAsync(lookup, cancellationToken).ConfigureAwait(false);
        return results.Count > 0 ? results[0] : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediathekItemMetadata>> SearchItemsAsync(MediathekItemLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        var topic = lookup.IsEpisode ? lookup.SeriesTopic?.Trim() : null;
        if (lookup.IsEpisode && string.IsNullOrWhiteSpace(topic))
        {
            return [];
        }

        var wanted = ParseLookupName(lookup, topic);
        var hasTitle = !string.IsNullOrWhiteSpace(wanted.Title);
        var hasNumbers = wanted.SeasonNumber.HasValue && wanted.EpisodeNumber.HasValue;
        if (!hasTitle && !hasNumbers)
        {
            return [];
        }

        var queries = new List<QueryFieldsDto>();
        if (!string.IsNullOrWhiteSpace(topic))
        {
            queries.Add(new QueryFieldsDto { Fields = [QueryFieldType.Topic], Query = topic });
        }

        if (hasTitle)
        {
            queries.Add(new QueryFieldsDto { Fields = [QueryFieldType.Title], Query = wanted.Title! });
        }

        var matches = RankCandidates(await SearchAsync(queries, cancellationToken).ConfigureAwait(false), wanted, topic);

        // The title derived from the file name may differ from the API title. For episodes with known numbers,
        // retry with the topic alone and match by season/episode.
        if (matches.Count == 0 && hasTitle && hasNumbers && queries.Count > 1)
        {
            var topicOnly = queries.Where(q => q.Fields.Contains(QueryFieldType.Topic)).ToList();
            matches = RankCandidates(await SearchAsync(topicOnly, cancellationToken).ConfigureAwait(false), wanted, topic);
        }

        return matches;
    }

    /// <inheritdoc />
    public async Task<MediathekSeriesMetadata?> ResolveSeriesAsync(
        string? name,
        string? path,
        IReadOnlyDictionary<string, string> providerIds,
        bool allowSearch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerIds);

        // 1. Download history of files inside the series folder, looked up via the API.
        if (!string.IsNullOrWhiteSpace(path))
        {
            IReadOnlyList<string> ids = [];
            try
            {
                ids = await _historyRepository.GetItemIdsByDirectoryAsync(path, MaxHistoryEntriesForSeries).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read the download history for {Path}", path);
            }

            foreach (var id in ids)
            {
                var entry = await GetEntryAsync(id, cancellationToken).ConfigureAwait(false);
                if (entry is not null && !string.IsNullOrWhiteSpace(entry.Topic))
                {
                    return new MediathekSeriesMetadata(entry.Topic, NullIfEmpty(entry.Channel));
                }
            }
        }

        // 2. Metadata embedded into files inside the series folder.
        foreach (var file in EnumerateMediaFiles(path).Take(MaxEmbeddedFilesForSeries))
        {
            var embedded = await _embeddedMetadataReader.ReadAsync(file, cancellationToken).ConfigureAwait(false);
            if (embedded is null || string.IsNullOrWhiteSpace(embedded.OriginalTopic))
            {
                continue;
            }

            var channel = embedded.Channel;
            if (string.IsNullOrWhiteSpace(channel) && !string.IsNullOrWhiteSpace(embedded.Id))
            {
                channel = (await GetEntryAsync(embedded.Id, cancellationToken).ConfigureAwait(false))?.Channel;
            }

            return new MediathekSeriesMetadata(embedded.OriginalTopic, NullIfEmpty(channel));
        }

        // 3. Topic search (prefer a topic that was stored by an earlier refresh).
        if (!allowSearch && !providerIds.ContainsKey(MediathekProviderConstants.TopicKey))
        {
            return null;
        }

        var searchName = providerIds.TryGetValue(MediathekProviderConstants.TopicKey, out var storedTopic) && !string.IsNullOrWhiteSpace(storedTopic)
            ? storedTopic
            : name;
        var results = await SearchSeriesAsync(searchName, cancellationToken).ConfigureAwait(false);
        return results.Count > 0 ? results[0] : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ResolvePagesAsync(string? directory, CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        var files = EnumerateMediaFiles(directory)

            // The broadcasters know less about a trailer than about an episode.
            .OrderBy(file => ExtraFolderRegex().IsMatch(Path.GetFileName(Path.GetDirectoryName(file)) ?? string.Empty))
            .ThenByDescending(file => file, StringComparer.Ordinal);
        foreach (var file in files.Take(MaxPages))
        {
            var metadata = await ResolveItemAsync(new MediathekItemLookup { Path = file, AllowSearch = false }, cancellationToken).ConfigureAwait(false);
            if (metadata?.WebsiteUrl is { } page && !pages.Contains(page))
            {
                pages.Add(page);
            }
        }

        return pages;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediathekSeriesMetadata>> SearchSeriesAsync(string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return [];
        }

        var queries = new List<QueryFieldsDto> { new() { Fields = [QueryFieldType.Topic], Query = name.Trim() } };
        var items = await SearchAsync(queries, cancellationToken).ConfigureAwait(false);
        return RankTopics(items, name);
    }

    /// <summary>
    /// Ranks API results by how well they match the wanted item. Results that do not match are dropped.
    /// </summary>
    /// <param name="items">The API results.</param>
    /// <param name="wanted">The parsed lookup information.</param>
    /// <param name="topic">The topic the results must belong to (episodes), or <c>null</c>.</param>
    /// <returns>The matching results, best first.</returns>
    internal IReadOnlyList<MediathekItemMetadata> RankCandidates(IEnumerable<ResultItemDto> items, VideoInfo wanted, string? topic)
    {
        return items
            .Select(item => (Item: item, Parsed: ParseItem(item.Topic, item.Title)))
            .Select(c => (c.Item, c.Parsed, Score: ScoreCandidate(c.Item, c.Parsed, wanted, topic)))
            .Where(c => c.Score.HasValue)
            .OrderByDescending(c => c.Score!.Value)
            .ThenByDescending(c => c.Item.Timestamp)
            .Select(c => FromApi(c.Item, c.Parsed, MediathekMetadataSource.Search))
            .ToList();
    }

    /// <summary>
    /// Calculates how well an API result matches the wanted item.
    /// </summary>
    /// <param name="item">The API result.</param>
    /// <param name="candidate">The parsed API result.</param>
    /// <param name="wanted">The parsed lookup information.</param>
    /// <param name="topic">The topic the result must belong to (episodes), or <c>null</c>.</param>
    /// <returns>The score (higher is better), or <c>null</c> if the result does not match.</returns>
    internal static int? ScoreCandidate(ResultItemDto item, VideoInfo candidate, VideoInfo wanted, string? topic)
    {
        if (!string.IsNullOrWhiteSpace(topic) && Similarity(topic, item.Topic) < MinTopicScore)
        {
            return null;
        }

        if (candidate.IsTrailer && !wanted.IsTrailer)
        {
            return null;
        }

        var score = 0;
        var numbersMatch = false;
        if (wanted.HasSeasonEpisodeNumbering && candidate.HasSeasonEpisodeNumbering)
        {
            if (wanted.SeasonNumber != candidate.SeasonNumber || wanted.EpisodeNumber != candidate.EpisodeNumber)
            {
                return null;
            }

            numbersMatch = true;
            score += 100;
        }

        var titleScore = string.IsNullOrWhiteSpace(wanted.Title) ? 0 : Similarity(wanted.Title, candidate.Title);
        if (!numbersMatch && titleScore < MinTitleScore)
        {
            return null;
        }

        score += titleScore;

        // Prefer the variant (audio description, sign language, clear language) the user actually has.
        score += wanted.HasAudiodescription == candidate.HasAudiodescription ? 5 : -5;
        score += wanted.HasSignLanguage == candidate.HasSignLanguage ? 5 : -5;
        score += wanted.HasClearLanguage == candidate.HasClearLanguage ? 5 : -5;

        // Movies: prefer the full-length version over short clips.
        if (!wanted.IsShow)
        {
            score += (int)Math.Min(item.Duration.TotalMinutes / 10, 10);
        }

        return score;
    }

    /// <summary>
    /// Groups API results by topic and ranks the topics by similarity to the given name.
    /// </summary>
    /// <param name="items">The API results.</param>
    /// <param name="name">The series name.</param>
    /// <returns>The matching topics with their most frequent channel, best first.</returns>
    internal static IReadOnlyList<MediathekSeriesMetadata> RankTopics(IEnumerable<ResultItemDto> items, string name)
    {
        return items
            .Where(i => !string.IsNullOrWhiteSpace(i.Topic))
            .GroupBy(i => i.Topic.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Group: g, Score: Similarity(name, g.Key)))
            .Where(g => g.Score >= MinTopicScore)
            .OrderByDescending(g => g.Score)
            .ThenByDescending(g => g.Group.Count())
            .Select(g => new MediathekSeriesMetadata(
                g.Group.First().Topic.Trim(),
                g.Group
                    .Where(i => !string.IsNullOrWhiteSpace(i.Channel))
                    .GroupBy(i => i.Channel, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(c => c.Count())
                    .Select(c => c.Key)
                    .FirstOrDefault()))
            .ToList();
    }

    /// <summary>
    /// Determines the series folder name of an episode from its path, skipping season and extra folders.
    /// </summary>
    /// <param name="episodePath">The path of the episode file.</param>
    /// <returns>The series folder name, or <c>null</c>.</returns>
    internal static string? GetSeriesFolderName(string? episodePath)
    {
        if (string.IsNullOrWhiteSpace(episodePath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(episodePath);
        while (!string.IsNullOrEmpty(directory))
        {
            var folderName = Path.GetFileName(directory);
            if (!SubFolderRegex().IsMatch(folderName))
            {
                return folderName;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cache.Dispose();
    }

    private static int Similarity(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return 0;
        }

        var left = Normalize(a);
        var right = Normalize(b);
        return Math.Max(Fuzz.Ratio(left, right), Fuzz.TokenSortRatio(left, right));
    }

    private static string Normalize(string value)
    {
        return WhitespaceRegex().Replace(NonWordRegex().Replace(value.ToLowerInvariant(), " "), " ").Trim();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static List<string> EnumerateMediaFiles(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 };
            return Directory.EnumerateFiles(directory, "*", options)
                .Where(f => f.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                    || f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)) // .strm first: no ffprobe needed
                .ThenBy(f => f, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool HasStoredResult([NotNullWhen(true)] MediaMetadata? metadata) => !string.IsNullOrWhiteSpace(metadata?.Title);

    private static string? GetProviderId(MediathekItemLookup lookup) =>
        lookup.ProviderIds.TryGetValue(MediathekProviderConstants.IdKey, out var id) ? NullIfEmpty(id?.Trim()) : null;

    /// <summary>
    /// Tells whether the user assigned another item in Jellyfin. That only counts if the item in the history is no
    /// longer available: when the file was replaced, Jellyfin still has the ID of the old one.
    /// </summary>
    private async Task<bool> IsAssignedToAnotherAsync(MediaMetadata embedded, string? historyId, string? providerId, CancellationToken cancellationToken)
    {
        if (providerId is null || string.Equals(providerId, embedded.Id, StringComparison.Ordinal))
        {
            return false;
        }

        return historyId is null || await GetEntryAsync(historyId, cancellationToken).ConfigureAwait(false) is null;
    }

    private async Task<string?> GetHistoryIdAsync(MediathekItemLookup lookup)
    {
        if (string.IsNullOrWhiteSpace(lookup.Path))
        {
            return null;
        }

        try
        {
            return await _historyRepository.GetItemIdByPathAsync(lookup.Path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the download history for {Path}", lookup.Path);
            return null;
        }
    }

    private async Task<ResultItemDto?> GetEntryAsync(string id, CancellationToken cancellationToken)
    {
        var cacheKey = "entry:" + id;
        if (_cache.TryGetValue(cacheKey, out ResultItemDto? cached))
        {
            return cached;
        }

        try
        {
            var group = await _apiClient.GetEntryByIdAsync(id, cancellationToken).ConfigureAwait(false);
            var entry = group?.GetVersion(id);
            _cache.Set(cacheKey, entry, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _cacheDuration, Size = 1 });
            return entry;
        }
        catch (MediathekException ex)
        {
            _logger.LogWarning(ex, "Could not look up MediathekViewWeb entry {Id}", id);
            return null;
        }
    }

    private async Task<IReadOnlyList<ResultItemDto>> SearchAsync(List<QueryFieldsDto> queries, CancellationToken cancellationToken)
    {
        var cacheKey = "search:" + string.Join('|', queries.Select(q => string.Join(',', q.Fields) + "=" + q.Query.ToLowerInvariant()));
        if (_cache.TryGetValue(cacheKey, out IReadOnlyList<ResultItemDto>? cached) && cached is not null)
        {
            return cached;
        }

        try
        {
            var query = new ApiQueryDto
            {
                Queries = new Collection<QueryFieldsDto>(queries),
                Size = SearchPageSize,
                SortBy = SortBy.Timestamp,
                SortOrder = SortOrder.Desc,
            };
            var result = await _apiClient.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            var items = result.Groups.SelectMany(g => g.Versions).ToList();
            _cache.Set(cacheKey, (IReadOnlyList<ResultItemDto>)items, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _cacheDuration, Size = 1 });
            return items;
        }
        catch (MediathekException ex)
        {
            _logger.LogWarning(ex, "MediathekViewWeb search failed");
            return [];
        }
    }

    private VideoInfo ParseLookupName(MediathekItemLookup lookup, string? topic)
    {
        var name = lookup.Name ?? string.Empty;
        var parsed = ParseItem(topic, name);
        parsed.SeasonNumber = lookup.SeasonNumber ?? parsed.SeasonNumber;
        parsed.EpisodeNumber = lookup.EpisodeNumber ?? parsed.EpisodeNumber;
        parsed.IsShow = lookup.IsEpisode;

        // A name that only consisted of numbering (e.g. "S01E02") does not carry a title.
        if (string.IsNullOrWhiteSpace(parsed.Title) || NumberingOnlyRegex().IsMatch(parsed.Title))
        {
            parsed.Title = string.Empty;
        }

        return parsed;
    }

    private VideoInfo ParseItem(string? topic, string title)
    {
        try
        {
            var parsed = _videoParser.ParseVideoInfo(topic, title);
            if (parsed is not null)
            {
                return parsed;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not parse title {Title}", title);
        }

        return new VideoInfo { Title = title, Topic = topic ?? string.Empty };
    }

    private MediathekItemMetadata FromApi(ResultItemDto item, MediathekMetadataSource source)
    {
        return FromApi(item, ParseItem(item.Topic, item.Title), source);
    }

    private static MediathekItemMetadata FromApi(ResultItemDto item, VideoInfo parsed, MediathekMetadataSource source)
    {
        return new MediathekItemMetadata
        {
            Id = NullIfEmpty(item.Id),
            Name = string.IsNullOrWhiteSpace(parsed.Title) ? item.Title : parsed.Title,
            OriginalTitle = item.Title,
            Topic = item.Topic ?? string.Empty,
            Channel = NullIfEmpty(item.Channel),
            Description = NullIfEmpty(item.Description),
            Timestamp = item.Timestamp == default ? null : item.Timestamp,
            Duration = item.Duration > TimeSpan.Zero ? item.Duration : null,
            WebsiteUrl = NullIfEmpty(item.WebsiteUrl),
            SeasonNumber = parsed.SeasonNumber,
            EpisodeNumber = parsed.EpisodeNumber,
            AbsoluteEpisodeNumber = parsed.AbsoluteEpisodeNumber,
            SubtitleUrls = item.SubtitleUrls,
            Source = source,
        };
    }

    private MediathekItemMetadata FromEmbedded(MediaMetadata metadata)
    {
        // Only files of older plugin versions have to be read again. Otherwise, without a stored number there is none.
        var parsed = string.IsNullOrWhiteSpace(metadata.Title)
            ? ParseItem(metadata.OriginalTopic, metadata.OriginalTitle)
            : new VideoInfo { Title = metadata.Title };
        return new MediathekItemMetadata
        {
            Id = NullIfEmpty(metadata.Id),
            Name = string.IsNullOrWhiteSpace(parsed.Title) ? metadata.OriginalTitle : parsed.Title,
            OriginalTitle = metadata.OriginalTitle,
            Topic = metadata.OriginalTopic,
            Channel = NullIfEmpty(metadata.Channel),
            Description = NullIfEmpty(metadata.Description),
            Timestamp = metadata.Timestamp,
            Duration = metadata.DurationSeconds is > 0 ? TimeSpan.FromSeconds(metadata.DurationSeconds.Value) : null,
            WebsiteUrl = NullIfEmpty(metadata.WebsiteUrl),
            SeasonNumber = metadata.SeasonNumber ?? parsed.SeasonNumber,
            EpisodeNumber = metadata.EpisodeNumber ?? parsed.EpisodeNumber,
            AbsoluteEpisodeNumber = metadata.AbsoluteEpisodeNumber ?? parsed.AbsoluteEpisodeNumber,
            Source = MediathekMetadataSource.Embedded,
        };
    }

    [GeneratedRegex(@"^(Staffel|Season|Specials|Extras|Trailers|Interviews|Featurettes|Behind The Scenes|Deleted Scenes|Shorts)(\s*\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SubFolderRegex();

    [GeneratedRegex("^(?:trailers|interviews|extras)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtraFolderRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWordRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^[\s\-:]*(S\d+\s*E\d+|\d+)?[\s\-:]*$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberingOnlyRegex();
}
