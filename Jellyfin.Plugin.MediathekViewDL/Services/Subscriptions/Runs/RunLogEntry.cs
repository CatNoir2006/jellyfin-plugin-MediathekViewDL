using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// What a run decided about an entry, and why. An episode can have many of them, one for each language and more.
/// </summary>
/// <param name="Outcome">The decision.</param>
/// <param name="Episode">What all entries of the same episode or film have in common.</param>
/// <param name="Title">The title of the episode, or the one MediathekView has for an entry the plugin did not look at any closer.</param>
/// <param name="Version">Which version of the episode it is, e.g. "Französisch", or null if the plugin did not look at it any closer.</param>
/// <param name="Text">The reason, in German for the user.</param>
/// <param name="Channel">The channel.</param>
/// <param name="BroadcastAt">When it was broadcast.</param>
/// <param name="WebsiteUrl">The page of the broadcaster, if known.</param>
public sealed record RunLogEntry(RunOutcome Outcome, string Episode, string Title, string? Version, string Text, string Channel, DateTimeOffset BroadcastAt, string? WebsiteUrl);
