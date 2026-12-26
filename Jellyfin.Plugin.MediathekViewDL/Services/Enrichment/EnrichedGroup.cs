using System;
using System.Collections.Generic;
using System.Linq;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// An episode or film with all its versions and everything that is known about them.
/// </summary>
public sealed record EnrichedGroup
{
    private const string DefaultLanguage = "deu";
    private const string Unknown = "und";

    /// <summary>
    /// Gets the ID MediathekView gave the group, or null if it did not group the entry.
    /// </summary>
    public string? GroupId { get; init; }

    /// <summary>
    /// Gets the facts about the episode.
    /// </summary>
    public required EpisodeFacts Episode { get; init; }

    /// <summary>
    /// Gets the versions, at least one.
    /// </summary>
    public required IReadOnlyList<EnrichedVersion> Versions { get; init; }

    /// <summary>
    /// Gets arte's number of the programme, which all languages share, or null if the group is not from arte.
    /// </summary>
    public string? ArteProgramme => Versions.Select(version => ArteEpisodeUrl.GetProgramme(version.Entry.WebsiteUrl)).FirstOrDefault(programme => programme is not null);

    /// <summary>
    /// Gets the language of the original, if arte named it for one of the versions. The address of another one only says that it is
    /// the original ("VO"), and the same soundtrack would come under two languages.
    /// </summary>
    private string? OriginalLanguage => Versions
        .Select(version => version.Facts)
        .Where(facts => facts is { IsOriginal.Value: true, Language: { Source: FactSource.ExternalApi, Value: not Unknown } })
        .Select(facts => facts.Language!.Value)
        .FirstOrDefault();

    /// <summary>
    /// Gets the key of the group: the ID MediathekView gave it, arte's number of the programme, or otherwise the ID of the first
    /// version.
    /// </summary>
    public GroupKey Key => !string.IsNullOrWhiteSpace(GroupId) ? new GroupKey(GroupId, GroupKeyOrigin.MediathekView, Episode.Role)
        : ArteProgramme is { } programme ? new GroupKey(programme, GroupKeyOrigin.Arte, Episode.Role)
        : new GroupKey(Versions[0].Entry.Id, GroupKeyOrigin.Derived, Episode.Role);

    /// <summary>
    /// Gets the entry whose title and time a version is saved under. Those of arte have to go by the same name in all
    /// languages, or Jellyfin does not know that they belong together. The first one names the group.
    /// </summary>
    /// <param name="entry">The entry of the version.</param>
    /// <returns>The entry.</returns>
    public ResultItemDto GetNamingEntry(ResultItemDto entry) => ArteProgramme is null ? entry : Versions[0].Entry;

    /// <summary>
    /// Adds a group that is the same video of the same episode or film. The facts are merged like those of several sources,
    /// the versions are lined up. Versions of arte are named in different languages, there this group names the episode.
    /// </summary>
    /// <param name="other">The other group.</param>
    /// <returns>The merged group.</returns>
    public EnrichedGroup MergeWith(EnrichedGroup other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new EnrichedGroup
        {
            GroupId = GroupId ?? other.GroupId,
            Episode = ArteProgramme is null ? Episode.MergeWith(other.Episode) : Episode.CompleteWith(other.Episode),
            Versions = [.. Versions, .. other.Versions],
        };
    }

    /// <summary>
    /// Creates the video info of one version, which the stages after the enrichment still work with (#241).
    /// </summary>
    /// <param name="entry">The entry of the version.</param>
    /// <returns>The video info, or null if not even a title is known.</returns>
    public VideoInfo? ToVideoInfo(ResultItemDto entry)
    {
        var version = Versions.First(v => ReferenceEquals(v.Entry, entry)).Facts;
        if (Episode.Title is null)
        {
            return null;
        }

        return new VideoInfo
        {
            Topic = Episode.SeriesName?.Value ?? string.Empty,
            Title = Episode.Title.Value,
            SeasonNumber = Episode.SeasonNumber?.Value,
            EpisodeNumber = Episode.EpisodeNumber?.Value,
            AbsoluteEpisodeNumber = Episode.AbsoluteEpisodeNumber?.Value,
            PartNumber = Episode.PartNumber?.Value,
            IsShow = Episode.IsEpisode?.Value ?? false,
            IsMovie = Episode.IsMovie?.Value ?? false,
            IsTrailer = Episode.IsTrailer?.Value ?? false,
            IsInterview = Episode.IsInterview?.Value ?? false,
            Language = version.Language?.Value is Unknown ? OriginalLanguage ?? Unknown : version.Language?.Value ?? DefaultLanguage,
            SubtitleLanguage = version.SubtitleLanguage?.Value,
            IsOriginal = version.IsOriginal?.Value,
            HasAudiodescription = version.HasAudiodescription?.Value ?? false,
            HasSignLanguage = version.HasSignLanguage?.Value ?? false,
            HasClearLanguage = version.HasClearLanguage?.Value ?? false,
        };
    }
}
