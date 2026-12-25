using System.Collections.Generic;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Models;

/// <summary>
/// What a subscription would download, and why it leaves out the rest.
/// </summary>
/// <param name="Items">The entries it would download, with the path in the description.</param>
/// <param name="Run">The run with its decisions. Nothing was downloaded.</param>
public sealed record SubscriptionTestDto(IReadOnlyList<ResultItemDto> Items, SubscriptionRunDto Run);
