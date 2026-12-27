using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api;
using Broadcasters.Api.Ard;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Ard;

/// <summary>
/// Gets the versions of programmes from the ARD Mediathek.
/// </summary>
/// <remarks>
/// The page of the programme also says whether it is a trailer or another extra.
/// </remarks>
public class ArdVersionFinder : ProgrammeVersionFinder
{
    private readonly IArdClient _ardClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArdVersionFinder"/> class.
    /// </summary>
    /// <param name="ardClient">The client for the ARD.</param>
    /// <param name="videoParser">Reads from the title which version an entry of MediathekView is.</param>
    /// <param name="cache">Jellyfin's cache.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock, null for the one of the system.</param>
    /// <param name="outages">Remembers an outage after a restart.</param>
    public ArdVersionFinder(IArdClient ardClient, IVideoParser videoParser, IMemoryCache cache, ILogger<ArdVersionFinder> logger, TimeProvider? timeProvider = null, IOutageLog? outages = null)
        : base(videoParser, cache, logger, timeProvider, outages) => _ardClient = ardClient;

    /// <inheritdoc />
    public override string Broadcaster => "ARD";

    /// <inheritdoc />
    protected override string IdPrefix => "ard:";

    /// <inheritdoc />
    public override bool IsWanted(BaseDownloadSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SearchArdVersions == true;
    }

    /// <inheritdoc />
    public override string? GetProgramme(string? websiteUrl) => ArdPageUrl.GetProgramme(websiteUrl);

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<BroadcasterProgramme>?> AskBroadcasterAsync(string programme, CancellationToken cancellationToken)
    {
        if (await _ardClient.GetProgrammeAsync(programme, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            return null;
        }

        // Some versions have a page apart from the others, "Platt gemacht (klare Sprache)". Only its title says so: to the player
        // it is the normal sound, and the type is that of an extra. MediathekView's entry is right.
        return answer.Versions.Count == 0 || !IsNormal(null, answer.Title) ? [] : [answer];
    }

    /// <inheritdoc />
    protected override string? GetAddress(string programme, IReadOnlyList<ResultItemDto> listed) => ArdPageUrl.GetAddress(programme);
}
