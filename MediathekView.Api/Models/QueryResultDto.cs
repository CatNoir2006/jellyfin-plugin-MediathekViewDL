using System.Collections.Generic;

namespace MediathekView.Api.Models;

/// <summary>
/// Data transfer object for query results including metadata.
/// </summary>
public record QueryResultDto
{
    /// <summary>
    /// Gets the query information.
    /// </summary>
    public required QueryInfoDto QueryInfo { get; init; }

    /// <summary>
    /// Gets the episodes and films that were found, each with its versions.
    /// </summary>
    public required IReadOnlyList<ResultGroupDto> Groups { get; init; }
}
