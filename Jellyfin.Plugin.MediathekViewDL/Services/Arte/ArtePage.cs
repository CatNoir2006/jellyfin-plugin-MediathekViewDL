namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// What one of arte's language pages says about a programme.
/// </summary>
/// <param name="Url">The address of the page.</param>
/// <param name="Title">The title on the page.</param>
/// <param name="Subtitle">The second line of the title, if there is one. Often only this one names the episode.</param>
/// <param name="Description">The description, if there is one.</param>
public sealed record ArtePage(string Url, string Title, string? Subtitle, string? Description);
