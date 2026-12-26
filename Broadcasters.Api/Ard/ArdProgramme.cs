using System;
using System.Collections.Generic;
using MediathekView.Api.Models.Enums;
using MediathekView.Api.Models.ResourceItem;

namespace Broadcasters.Api.Ard;

/// <summary>
/// What a page of the ARD Mediathek says about a programme.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Type">What it is, or null if the ARD does not say it.</param>
/// <param name="Duration">The duration, zero if it is unknown.</param>
/// <param name="Versions">The versions, none if it cannot be watched.</param>
/// <param name="Subtitles">The subtitles, which fit all versions.</param>
public sealed record ArdProgramme(string Title, ResultGroupType? Type, TimeSpan Duration, IReadOnlyList<ArdVersion> Versions, IReadOnlyList<SubtitleUrlDto> Subtitles)
{
    /// <summary>
    /// Gets the season if the series only has a single one, null otherwise. Those with several have it in the titles.
    /// </summary>
    public int? OnlySeason { get; init; }

    /// <summary>
    /// Gets the answer for a page that does not exist.
    /// </summary>
    public static ArdProgramme NotFound { get; } = new(string.Empty, null, TimeSpan.Zero, [], []);
}
