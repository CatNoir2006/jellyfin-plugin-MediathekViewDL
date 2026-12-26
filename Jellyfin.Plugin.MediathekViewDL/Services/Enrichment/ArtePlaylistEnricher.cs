using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// Looks up the language of an arte entry whose address does not name it. That is the playlist of the German page, and it starts
/// with the original if there is no German version. MediathekView does not say so: half of these entries are not German.
/// </summary>
public class ArtePlaylistEnricher : IEnricher
{
    /// <summary>
    /// After how many failures in a row arte is not asked for a while. Each further one could take as long as the timeout.
    /// </summary>
    internal const int MaxFailures = 3;

    /// <summary>
    /// The same with those that already failed before. A few playlists nobody can read must not keep the others from their turn.
    /// </summary>
    internal const int MaxRepeatedFailures = 10;

    private const string Unknown = "und";

    private const string PlaylistHost = "manifest-arte.akamaized.net";

    private const string CacheKey = "MediathekViewDL.arte-playlist:";

    // A German version can be added later.
    private static readonly TimeSpan _lifetime = TimeSpan.FromDays(1);

    // It can come back, and one that was announced can still appear.
    private static readonly TimeSpan _lifetimeOfGone = TimeSpan.FromHours(1);

    private static readonly TimeSpan _pause = TimeSpan.FromMinutes(10);

    // Then the entry is not worth waiting for, and it is only asked for once a day.
    private static readonly TimeSpan _maxWait = TimeSpan.FromDays(1);

    private static readonly TimeSpan _failureLifetime = TimeSpan.FromDays(7);

    private readonly IArteClient _arteClient;
    private readonly IMemoryCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private int _failures;
    private int _newFailures;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtePlaylistEnricher"/> class.
    /// </summary>
    /// <param name="arteClient">The client for arte.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    public ArtePlaylistEnricher(IArteClient arteClient, IMemoryCache cache, TimeProvider? timeProvider = null)
    {
        _arteClient = arteClient;
        _cache = cache;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public FactSource Source => FactSource.ExternalApi;

    /// <inheritdoc />
    public async Task<EntryFacts?> EnrichAsync(EnrichmentContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (GetPlaylist(context.Entry) is not { } playlist)
        {
            return null;
        }

        if (await GetSoundtrackAsync(playlist, cancellationToken).ConfigureAwait(false) is { Soundtrack: { } sound })
        {
            return new EntryFacts(
                EpisodeFacts.Empty,
                new VersionFacts
                {
                    Language = new Fact<string>(sound.Language, Source),
                    IsOriginal = new Fact<bool>(sound.IsOriginal, Source),
                    HasAudiodescription = new Fact<bool>(sound.HasAudioDescription, Source),
                });
        }

        // It must not count as German: the real German version would never be loaded.
        return new EntryFacts(
            EpisodeFacts.Empty,
            new VersionFacts
            {
                Language = new Fact<string>(Unknown, Source),
                CanBeAskedAgain = new Fact<bool>(CanBeAskedAgain(playlist), Source),
            });
    }

    private static string? GetPlaylist(ResultItemDto entry)
    {
        var addresses = entry.VideoUrls.Select(video => video.Url).ToList();
        return ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) is null || !string.IsNullOrWhiteSpace(entry.Language) || addresses.Exists(url => ArteVersion.ReadCode(url) is not null)
            ? null
            : addresses.Find(url => Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.Host.EndsWith(PlaylistHost, StringComparison.OrdinalIgnoreCase));
    }

    private static string GetFailureKey(string playlist) => $"{CacheKey}{playlist}.failing";

    private bool CanBeAskedAgain(string playlist) => !_cache.TryGetValue(CacheKey + playlist, out _)
        && !(_cache.TryGetValue(GetFailureKey(playlist), out Failure? failure) && _timeProvider.GetUtcNow() - failure!.Since >= _maxWait);

    private async Task<ArteSoundtrackAnswer?> GetSoundtrackAsync(string playlist, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(CacheKey + playlist, out ArteSoundtrackAnswer? known))
        {
            return known;
        }

        var now = _timeProvider.GetUtcNow();
        var failure = _cache.Get<Failure>(GetFailureKey(playlist));
        if (IsRecent(_cache.Get<Failure>(CacheKey)) || IsRecent(failure))
        {
            return null;
        }

        var answer = await _arteClient.GetFirstSoundtrackAsync(playlist, cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            if (answer is not null)
            {
                (_failures, _newFailures) = (0, 0);
                _cache.Remove(GetFailureKey(playlist));
                return _cache.Set(CacheKey + playlist, answer, answer.Soundtrack is null ? _lifetimeOfGone : _lifetime);
            }

            _failures++;
            _newFailures += failure is null ? 1 : 0;
            _cache.Set(GetFailureKey(playlist), new Failure(failure?.Since ?? now, now), _failureLifetime);
            if (_newFailures >= MaxFailures || _failures >= MaxRepeatedFailures)
            {
                (_failures, _newFailures) = (0, 0);
                _cache.Set(CacheKey, new Failure(now, now), _failureLifetime);
            }
        }

        return null;

        bool IsRecent(Failure? other) => other is not null && now - other.Last < (now - other.Since < _maxWait ? _pause : _lifetime);
    }

    private sealed record Failure(DateTimeOffset Since, DateTimeOffset Last);
}
