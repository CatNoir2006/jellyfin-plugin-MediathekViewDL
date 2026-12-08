namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Metadata of a MediathekViewWeb topic, used for series.
/// </summary>
/// <param name="Topic">The topic (series name).</param>
/// <param name="Channel">The broadcaster / channel, if known.</param>
public sealed record MediathekSeriesMetadata(string Topic, string? Channel);
