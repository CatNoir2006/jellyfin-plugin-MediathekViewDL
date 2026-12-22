using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// An episode or film with all its versions and everything that is known about them.
/// </summary>
public sealed record EnrichedGroup
{
    private const string DefaultLanguage = "deu";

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
            IsTrailer = Episode.IsTrailer?.Value ?? false,
            IsInterview = Episode.IsInterview?.Value ?? false,
            Language = version.Language?.Value ?? DefaultLanguage,
            HasAudiodescription = version.HasAudiodescription?.Value ?? false,
            HasSignLanguage = version.HasSignLanguage?.Value ?? false,
            HasClearLanguage = version.HasClearLanguage?.Value ?? false,
        };
    }
}
