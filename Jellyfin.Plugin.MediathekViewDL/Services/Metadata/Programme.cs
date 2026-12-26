using System;
using System.Text.RegularExpressions;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// A programme, to tell apart what has the same title. Many episodes are only called like their series: "28 Minuten",
/// "Rendezvous Kultur", "Westpol".
/// </summary>
/// <param name="Number">The number of the programme, "084085-282-A". Only arte has one, for others it is the address of the page.</param>
/// <param name="Duration">The length, zero if it is unknown.</param>
/// <param name="HasEpisodeNumber">Whether season and episode are known.</param>
public sealed partial record Programme(string Number, TimeSpan Duration, bool HasEpisodeNumber)
{
    /// <summary>
    /// Gets the broadcaster, null for arte.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>
    /// Gets the version, null for arte. Without a number, the length only tells something about two of the same: an audio
    /// description has a page of its own, too, and belongs to the same programme.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>
    /// Gets the day of the broadcast if the episode is only called like its series, null otherwise and for arte.
    /// </summary>
    public string? Day { get; init; }

    /// <summary>
    /// Gets a value indicating whether it is one of arte.
    /// </summary>
    public bool IsArte => Channel is null;

    /// <summary>
    /// Gets the programme of a version.
    /// </summary>
    /// <param name="version">The version.</param>
    /// <returns>The programme, or null if nothing tells it from others.</returns>
    public static Programme? Of(PlannedVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var (entry, plan) = version;
        var hasEpisodeNumber = plan is { SeasonNumber: not null, EpisodeNumber: not null };
        return ArteEpisodeUrl.GetProgramme(entry.WebsiteUrl) is { } number ? new Programme(number, entry.Duration, hasEpisodeNumber)
            : hasEpisodeNumber || plan.AbsoluteEpisodeNumber is not null ? null
            : OfOthers(entry.WebsiteUrl, entry.Duration, entry.Channel, (plan.Language, plan.HasAudiodescription, plan.HasSignLanguage, plan.HasClearLanguage), GetDay(entry.Title, entry.Topic, entry.Timestamp));
    }

    /// <summary>
    /// Gets the programme a file was downloaded from.
    /// </summary>
    /// <param name="metadata">What the plugin noted in the file, if anything.</param>
    /// <returns>The programme, or null if it is unknown.</returns>
    public static Programme? Of(MediaMetadata? metadata)
    {
        if (metadata is null)
        {
            return null;
        }

        var (duration, hasEpisodeNumber) = (TimeSpan.FromSeconds(metadata.DurationSeconds ?? 0), metadata is { SeasonNumber: not null, EpisodeNumber: not null });
        return (ArteEpisodeUrl.GetProgramme(metadata.WebsiteUrl) ?? ArteEpisodeUrl.GetProgrammeOfVideo(metadata.DownloadUrl)) is { } number ? new Programme(number, duration, hasEpisodeNumber)
            : hasEpisodeNumber || metadata.AbsoluteEpisodeNumber is not null ? null

            // Earlier versions of the plugin did not note the language, but it was nearly always German.
            : OfOthers(metadata.WebsiteUrl, duration, metadata.Channel, (metadata.Language ?? "deu", metadata.HasAudiodescription, metadata.HasSignLanguage, metadata.HasClearLanguage), GetDay(metadata.OriginalTitle, metadata.OriginalTopic, metadata.Timestamp));
    }

    /// <summary>
    /// Tells whether another programme with the same title shows something else.
    /// </summary>
    /// <remarks>
    /// arte lists some programmes twice, each time with a number of its own. They are equally long. But that says nothing about
    /// the episodes of a series, which all are. Other broadcasters have no number. There, another page of the same broadcaster is
    /// a new programme if the length differs. If not, it is the same one listed again, unless both are only called like their
    /// series ("Silvia kocht", always 24:30) and were broadcast on different days.
    /// </remarks>
    /// <param name="other">The other programme.</param>
    /// <returns>True if both are worth downloading.</returns>
    public bool IsOther(Programme other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (Number == other.Number || Channel != other.Channel)
        {
            return false;
        }

        if (!IsArte)
        {
            return (Day is not null && other.Day is not null && Day != other.Day) || (Version == other.Version && CutLength.IsSame(Duration, other.Duration) == false);
        }

        // "084085-282-A" and "084085-283-A" are two episodes, "129417-003-A" and "129417-003-F" the same one, but it can be cut
        // in another way.
        var (series, episode) = Split(Number);
        var (otherSeries, otherEpisode) = Split(other.Number);
        if (series == otherSeries && episode != otherEpisode)
        {
            return true;
        }

        var canBeListedTwice = series == otherSeries
            || HasEpisodeNumber || other.HasEpisodeNumber
            || !(ArteEpisodeUrl.IsPartOfSeries(Number) || ArteEpisodeUrl.IsPartOfSeries(other.Number));
        return !canBeListedTwice || CutLength.IsSame(Duration, other.Duration) != true;
    }

    // Not for an episode with a number: two with the same one are the same.
    private static Programme? OfOthers(string? page, TimeSpan duration, string? channel, (string? Language, bool? IsAudioDescription, bool? IsSignLanguage, bool? IsClearLanguage) version, string? day) =>
        string.IsNullOrWhiteSpace(page) || string.IsNullOrWhiteSpace(channel) ? null : new Programme(page, duration, false)
        {
            Channel = channel,
            Version = $"{version.Language} {version.IsAudioDescription == true} {version.IsSignLanguage == true} {version.IsClearLanguage == true}",
            Day = day,
        };

    // "Westpol (Gebärdensprache)" is only called like its series, too.
    private static string? GetDay(string? title, string? topic, DateTimeOffset? airTime) =>
        airTime > DateTimeOffset.UnixEpoch && !string.IsNullOrWhiteSpace(topic) && string.Equals(Addition().Replace(title ?? string.Empty, string.Empty).Trim(), topic.Trim(), StringComparison.OrdinalIgnoreCase)
            ? BroadcastTime.ToGermanDate(airTime.Value)
            : null;

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex Addition();

    private static (string Series, string Episode) Split(string number)
    {
        var parts = number.Split('-');
        return (parts[0], parts[1]);
    }
}
