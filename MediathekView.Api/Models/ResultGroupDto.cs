using System;
using System.Collections.Generic;
using System.Linq;
using MediathekView.Api.Models.Enums;

namespace MediathekView.Api.Models;

/// <summary>
/// One episode or film with all its versions (German, original version, audio description, sign language, ...).
/// </summary>
/// <remarks>
/// MediathekView lists every version as an entry of its own and does not group them, so today every group
/// has exactly one version and all fields besides <see cref="Versions"/> are empty. They are filled as soon
/// as MediathekView delivers the data. Groups are only ever merged, never split up.
/// </remarks>
public record ResultGroupDto
{
    /// <summary>
    /// Gets the ID MediathekView gave the group, or null if the entry was not grouped by MediathekView.
    /// </summary>
    public string? GroupId { get; init; }

    /// <summary>
    /// Gets the season number, or null if MediathekView does not name it.
    /// </summary>
    public int? SeasonNumber { get; init; }

    /// <summary>
    /// Gets the episode number, or null if MediathekView does not name it.
    /// </summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>
    /// Gets the type, or null if MediathekView does not name it.
    /// </summary>
    public ResultGroupType? Type { get; init; }

    /// <summary>
    /// Gets the tags.
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// Gets the versions, at least one.
    /// </summary>
    public required IReadOnlyList<ResultItemDto> Versions { get; init; }

    /// <summary>
    /// Creates the group of an entry that MediathekView did not group.
    /// </summary>
    /// <param name="version">The only version.</param>
    /// <returns>The group.</returns>
    public static ResultGroupDto FromSingleVersion(ResultItemDto version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new ResultGroupDto { Versions = [version] };
    }

    /// <summary>
    /// Gets the version with the given MediathekView ID.
    /// </summary>
    /// <param name="id">The ID of the MediathekView entry.</param>
    /// <returns>The version, or null if the group does not have it.</returns>
    public ResultItemDto? GetVersion(string id) => Versions.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.Ordinal));
}
