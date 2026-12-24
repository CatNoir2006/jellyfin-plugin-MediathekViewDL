using System;
using System.Collections.ObjectModel;
using MediathekView.Api.Models.Enums;

namespace MediathekView.Api.Models;

/// <summary>
/// Defines the DTO for the MediathekViewWeb API query.
/// </summary>
public record ApiQueryDto
{
    /// <summary>
    /// The most entries the API sends at once. It ignores a larger <see cref="Size"/> without an error.
    /// </summary>
    public const int MaxSize = 1000;

    /// <summary>
    /// The number of entries that can be reached at all. The API fails when <see cref="Offset"/> and <see cref="Size"/> go beyond.
    /// </summary>
    public const int MaxResults = 10000;

    /// <summary>
    /// Gets the list of queries to filter the search.
    /// </summary>
    public Collection<QueryFieldsDto> Queries { get; init; } = new();

    /// <summary>
    /// Gets or sets the field to sort by.
    /// </summary>
    public SortBy SortBy { get; set; } = SortBy.Timestamp;

    /// <summary>
    /// Gets or sets the sort order.
    /// </summary>
    public SortOrder SortOrder { get; set; } = SortOrder.Desc;

    /// <summary>
    /// Gets or sets a value indicating whether to include future broadcasts.
    /// </summary>
    public bool Future { get; set; }

    /// <summary>
    /// Gets or sets the offset for pagination.
    /// </summary>
    public int Offset { get; set; }

    /// <summary>
    /// Gets or sets the number of results to return.
    /// </summary>
    public int Size { get; set; } = 25;

    /// <summary>
    /// Gets or sets a value indicating whether to go on with the following pages, when criteria the API does not
    /// know leave fewer than <see cref="Size"/> results. Off for callers that go through the pages themselves.
    /// </summary>
    public bool FillPage { get; set; } = true;

    /// <summary>
    /// Gets or sets the minimum duration in seconds for search results.
    /// </summary>
    public int? MinDuration { get; set; }

    /// <summary>
    /// Gets or sets the maximum duration in seconds for search results.
    /// </summary>
    public int? MaxDuration { get; set; }

    /// <summary>
    /// Gets or sets the minimum broadcast date for search results.
    /// </summary>
    public DateTimeOffset? MinBroadcastDate { get; set; }

    /// <summary>
    /// Gets or sets the maximum broadcast date for search results.
    /// </summary>
    public DateTimeOffset? MaxBroadcastDate { get; set; }
}
