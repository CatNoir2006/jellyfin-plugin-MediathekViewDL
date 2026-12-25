using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// A version the subscription does not want.
/// </summary>
/// <param name="Entry">The MediathekView entry.</param>
/// <param name="Reason">The reason.</param>
/// <param name="Text">The reason in words, for the log.</param>
public sealed record SkippedVersion(ResultItemDto Entry, SkipReason Reason, string Text)
{
    /// <summary>
    /// Gets the 3-letter ISO code of the language, if it is known.
    /// </summary>
    public string? Language { get; init; }
}
