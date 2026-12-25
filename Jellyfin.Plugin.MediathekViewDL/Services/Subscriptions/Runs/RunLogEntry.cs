using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// What a run decided about an entry, and why.
/// </summary>
/// <param name="Outcome">The decision.</param>
/// <param name="Title">The title.</param>
/// <param name="Text">The reason, in German for the user.</param>
/// <param name="Channel">The channel.</param>
/// <param name="BroadcastAt">When it was broadcast.</param>
/// <param name="WebsiteUrl">The page of the broadcaster, if known.</param>
public sealed record RunLogEntry(RunOutcome Outcome, string Title, string Text, string Channel, DateTimeOffset BroadcastAt, string? WebsiteUrl);
