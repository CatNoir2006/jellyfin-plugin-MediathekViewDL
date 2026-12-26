using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Broadcasters;

/// <summary>
/// Gets the versions of programmes from the broadcaster itself. One entry in MediathekView is enough to find them all.
/// </summary>
public interface IVersionFinder
{
    /// <summary>
    /// Gets the name of the broadcaster, "arte" or "ARD".
    /// </summary>
    string Broadcaster { get; }

    /// <summary>
    /// Tells whether a subscription wants the broadcaster to be asked.
    /// </summary>
    /// <param name="settings">The settings of the subscription.</param>
    /// <returns>True if so.</returns>
    bool IsWanted(BaseDownloadSettings settings);

    /// <summary>
    /// Gets the programme of a page.
    /// </summary>
    /// <param name="websiteUrl">The address of the page.</param>
    /// <returns>The same text for all versions of the programme, or null if the page is not from this broadcaster.</returns>
    string? GetProgramme(string? websiteUrl);

    /// <summary>
    /// Puts the versions the broadcaster names in place of the entries of its programmes. Entries of others stay as they
    /// are, and so do those of programmes it has nothing for.
    /// </summary>
    /// <param name="groups">What the search found.</param>
    /// <param name="keepUnanswered">Whether to keep the entries of programmes it could not be asked about. For a download they
    /// have to wait: MediathekView can have other titles and languages, and the same episode would come once more with the next answer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="report">Gets how many programmes the broadcaster was asked about, and how many there are.</param>
    /// <param name="patience">How long to ask at most, null for as long as it takes. The next call goes on with the others.</param>
    /// <returns>The groups.</returns>
    Task<IReadOnlyList<ResultGroupDto>> CompleteAsync(IReadOnlyList<ResultGroupDto> groups, bool keepUnanswered, CancellationToken cancellationToken, Action<int, int>? report = null, TimeSpan? patience = null);

    /// <summary>
    /// Tells whether the broadcaster does not show a programme now, because it is not for the young. That is so from 6 to 22 o'clock, and
    /// <see cref="CompleteAsync"/> leaves its entries as they are.
    /// </summary>
    /// <param name="programme">The programme, see <see cref="GetProgramme"/>.</param>
    /// <returns>True if that is the last thing the broadcaster said about it. Only of interest for entries <see cref="CompleteAsync"/> has just
    /// returned, as the next answer can be another one.</returns>
    bool IsAgeRestricted(string programme);
}
