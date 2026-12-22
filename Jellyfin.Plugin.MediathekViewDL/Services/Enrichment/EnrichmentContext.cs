using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Enrichment;

/// <summary>
/// The entry a source is asked about.
/// </summary>
/// <param name="Group">The group the entry belongs to.</param>
/// <param name="Entry">The entry, one of the versions of the group.</param>
/// <param name="SeriesName">The name of the series, if the caller knows it better than the topic, otherwise null.</param>
/// <param name="Known">What the lower sources already found out about this entry.</param>
public sealed record EnrichmentContext(ResultGroupDto Group, ResultItemDto Entry, string? SeriesName, EntryFacts Known);
