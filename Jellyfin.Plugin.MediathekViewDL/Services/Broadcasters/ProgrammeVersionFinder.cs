using System;
using System.Collections.Generic;
using System.Linq;
using Broadcasters.Api;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;

/// <summary>
/// Puts the versions in place of the entries of MediathekView, for the ARD and the ZDF: both have one page for all versions of a
/// programme, and the player there names every one with its language.
/// </summary>
/// <remarks>
/// MediathekView lists every version by itself, and some not at all. So there is one group with everything that belongs together.
/// </remarks>
public abstract class ProgrammeVersionFinder : VersionFinder<BroadcasterProgramme>
{
    private const string German = "deu";
    private const string Unknown = "und";

    private readonly IVideoParser _videoParser;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProgrammeVersionFinder"/> class.
    /// </summary>
    /// <param name="videoParser">Reads from the title which version an entry of MediathekView is.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart.</param>
    protected ProgrammeVersionFinder(IVideoParser videoParser, IMemoryCache cache, ILogger logger, TimeProvider? timeProvider, IOutageLog? outages)
        : base(cache, logger, timeProvider, outages) => _videoParser = videoParser;

    /// <summary>
    /// Gets how many programmes the broadcaster is asked about in one run. It has more of them than arte, and one or two short requests are enough.
    /// </summary>
    protected override int MaxProgrammes => 1000;

    /// <summary>
    /// Gets a value indicating whether the subtitles of the broadcaster count more than those MediathekView lists.
    /// </summary>
    protected virtual bool HasBetterSubtitles => false;

    /// <inheritdoc />
    protected override IEnumerable<ResultGroupDto> CreateGroups(string programme, IReadOnlyDictionary<string, IReadOnlyList<BroadcasterProgramme>> answers, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(answers);

        var (answer, others) = Adapt(answers[programme][0], listed);
        foreach (var entry in others)
        {
            yield return ResultGroupDto.FromSingleVersion(entry);
        }

        listed = listed.Except(others, ReferenceEqualityComparer.Instance).Cast<ResultItemDto>().ToList();
        if (listed.Count == 0)
        {
            yield break;
        }

        var former = listed.ToLookup(entry => FindVersion(entry, answer.Versions));
        var normal = answer.Versions.Where(version => GetKind(version) == VersionKind.Normal).SelectMany(version => former[version]).FirstOrDefault();

        // They all go by one name and time, or Jellyfin would not know that they belong together.
        var main = (normal ?? listed[0]) with
        {
            Title = normal?.Title ?? answer.Title,
            WebsiteUrl = normal?.WebsiteUrl ?? GetAddress(programme, listed),
        };
        var versions = answer.Versions
            .OrderBy(version => GetKind(version) != VersionKind.Normal)
            .Select(version => CreateEntry(programme, version, answer, main, former[version].ToList()))
            .ToList();

        // A version the broadcaster does not name (any more), but MediathekView still lists.
        foreach (var entry in former[null])
        {
            var kind = GetKind(entry.Topic, entry.Title);
            versions.Add(entry with
            {
                Title = main.Title,
                Timestamp = main.Timestamp,
                WebsiteUrl = main.WebsiteUrl,
                Language = kind.IsOriginal ? Unknown : German,
                IsOriginal = kind.IsOriginal ? true : null,
                HasAudiodescription = kind.HasAudioDescription,
                HasSignLanguage = kind.HasSignLanguage,
                HasClearLanguage = kind.HasClearLanguage,
            });
        }

        // "Folge 6: Verloren" is S01E06 if there is no other season. A larger number is a year.
        var info = _videoParser.ParseVideoInfo(main.Topic, main.Title);
        var episode = answer.Episode ?? (info?.AbsoluteEpisodeNumber < 1000 ? info.AbsoluteEpisodeNumber : null);
        var isMissing = answer is { Type: null, Season: not null } && episode is not null && info is { HasSeasonEpisodeNumbering: false, IsTrailer: false };
        yield return new ResultGroupDto
        {
            Type = answer.Type ?? (isMissing && answer.Episode is not null ? ResultGroupType.Episode : null),
            SeasonNumber = isMissing ? answer.Season : null,
            EpisodeNumber = isMissing ? episode : null,
            Versions = versions,
        };
    }

    /// <summary>
    /// Fits the answer to the entries of MediathekView.
    /// </summary>
    /// <param name="answer">The answer.</param>
    /// <param name="listed">The entries, at least one.</param>
    /// <returns>The answer, and the entries that are something else and stay as they are.</returns>
    protected virtual (BroadcasterProgramme Answer, IReadOnlyList<ResultItemDto> Others) Adapt(BroadcasterProgramme answer, IReadOnlyList<ResultItemDto> listed) => (answer, []);

    /// <summary>
    /// Gets the address all versions go by, if MediathekView does not list the normal one.
    /// </summary>
    /// <param name="programme">The programme.</param>
    /// <param name="listed">The entries of MediathekView, at least one.</param>
    /// <returns>The address.</returns>
    protected virtual string? GetAddress(string programme, IReadOnlyList<ResultItemDto> listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        return listed[0].WebsiteUrl;
    }

    /// <summary>
    /// Reads from a title which version it is.
    /// </summary>
    /// <param name="topic">The topic.</param>
    /// <param name="title">The title.</param>
    /// <returns>True if it is the normal one.</returns>
    protected bool IsNormal(string? topic, string title) => GetKind(topic, title) == VersionKind.Normal;

    private ResultItemDto CreateEntry(string programme, ProgrammeVersion version, BroadcasterProgramme answer, ResultItemDto main, List<ResultItemDto> former)
    {
        // They are German, which MediathekView does not say. Only next to the original it has to: it would give them its own language.
        var listed = former.Prepend(main).Select(entry => entry.SubtitleUrls).FirstOrDefault(urls => urls.Count > 0) ?? [];
        var subtitles = listed.Count == 0 || (HasBetterSubtitles && answer.Subtitles.Count > 0) ? answer.Subtitles : listed;
        return main with
        {
            // The ID of MediathekView, if there is one: with it, Jellyfin finds the metadata again.
            Id = former.Count > 0 ? former[0].Id : $"{IdPrefix}{programme}:{version.Language}{(version.HasAudioDescription ? "-ad" : string.Empty)}{(version.HasClearLanguage ? "-ks" : string.Empty)}{(version.HasSignLanguage ? "-dgs" : string.Empty)}",
            Duration = answer.Duration > TimeSpan.Zero ? answer.Duration : main.Duration,
            Size = null,
            Language = version.Language,
            IsOriginal = version.IsOriginal ? true : null,
            HasAudiodescription = version.HasAudioDescription,
            HasSignLanguage = version.HasSignLanguage,
            HasClearLanguage = version.HasClearLanguage,
            VideoUrls = version.VideoUrls,
            SubtitleUrls = subtitles.Select(url => url with { Language = version.IsOriginal ? url.Language ?? German : url.Language == German ? null : url.Language }).ToList(),
            Replaces = former,
        };
    }

    /// <summary>
    /// Finds out which version an entry of MediathekView is. Each one is only a single version, or another language would count as
    /// downloaded with it.
    /// </summary>
    private ProgrammeVersion? FindVersion(ResultItemDto entry, IReadOnlyList<ProgrammeVersion> versions)
    {
        var addresses = entry.VideoUrls.Select(video => video.Url).ToHashSet();
        var kind = GetKind(entry.Topic, entry.Title);
        return versions.FirstOrDefault(version => version.VideoUrls.Any(video => addresses.Contains(video.Url)))
            ?? versions.FirstOrDefault(version => GetKind(version) == kind)

            // Its title only says that it is not German if there is a German one, too.
            ?? (kind == VersionKind.Normal && versions.Count == 1 && versions[0].IsOriginal ? versions[0] : null);
    }

    private static VersionKind GetKind(ProgrammeVersion version) => new(version.IsOriginal, version.HasAudioDescription, version.HasSignLanguage, version.HasClearLanguage);

    private VersionKind GetKind(string? topic, string title) => _videoParser.ParseVideoInfo(topic, title) is { } info
        ? new VersionKind(info.Language != German, info.HasAudiodescription, info.HasSignLanguage, info.HasClearLanguage)
        : VersionKind.Normal;

    private sealed record VersionKind(bool IsOriginal, bool HasAudioDescription, bool HasSignLanguage, bool HasClearLanguage)
    {
        public static VersionKind Normal { get; } = new(false, false, false, false);
    }
}
