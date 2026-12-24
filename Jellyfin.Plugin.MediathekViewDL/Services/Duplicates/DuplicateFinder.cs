using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;

/// <inheritdoc />
public partial class DuplicateFinder : IDuplicateFinder
{
    private const string German = "deu";

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly ILocalMediaScanner _localMediaScanner;
    private readonly IFileNameBuilderService _fileNameBuilderService;
    private readonly IEmbeddedMetadataReader _metadataReader;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateFinder"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="localMediaScanner">The local media scanner.</param>
    /// <param name="fileNameBuilderService">The file name builder service.</param>
    /// <param name="metadataReader">Reads the language of a file in the library.</param>
    public DuplicateFinder(IDownloadHistoryRepository historyRepository, ILocalMediaScanner localMediaScanner, IFileNameBuilderService fileNameBuilderService, IEmbeddedMetadataReader metadataReader)
    {
        _historyRepository = historyRepository;
        _localMediaScanner = localMediaScanner;
        _fileNameBuilderService = fileNameBuilderService;
        _metadataReader = metadataReader;
    }

    /// <inheritdoc />
    public LocalEpisodeCache? ScanLibrary(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        if (!subscription.Download.EnhancedDuplicateDetection || subscription.IgnoreLocalFiles)
        {
            return null;
        }

        var directory = _fileNameBuilderService.GetSubscriptionBaseDirectory(subscription, DownloadContext.Subscription);
        return string.IsNullOrWhiteSpace(directory) ? null : _localMediaScanner.ScanDirectory(directory, subscription.Name);
    }

    /// <inheritdoc />
    public async Task<DuplicateCheck> FindAsync(GroupPlan plan, Subscription subscription, LocalEpisodeCache? library, bool honorHistory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(subscription);

        var missing = new List<PlannedVersion>();
        var existing = new List<ExistingVersion>();
        var unreadable = new HashSet<string>();
        foreach (var version in plan.Versions)
        {
            if (honorHistory && !subscription.IgnoreHistory && await IsInHistoryAsync(version.Entry, subscription.Id).ConfigureAwait(false))
            {
                existing.Add(new ExistingVersion(version, ExistenceReason.History, "it was already processed"));
            }
            else if (library is not null && await FindFileAsync(library, version, unreadable, cancellationToken).ConfigureAwait(false) is { } path)
            {
                existing.Add(new ExistingVersion(version, ExistenceReason.Library, $"it is in the library: {path}", path));
            }
            else
            {
                missing.Add(version);
            }
        }

        if (unreadable.Count > 0)
        {
            // Any of them could be in there, and how the others are saved depends on that file, too.
            existing.AddRange(missing.Select(version => new ExistingVersion(version, ExistenceReason.Unreadable, $"it has to wait, {unreadable.First()} cannot be read now") { IsProcessed = false }));
            return new DuplicateCheck(plan.Key, [], existing);
        }

        // arte lists the original version on the page of every language, each time with other subtitles.
        var known = existing.Select(other => GetSoundtrack(other.Version.Plan)).ToHashSet();
        var chosen = new List<PlannedVersion>();
        foreach (var same in missing.GroupBy(version => GetSoundtrack(version.Plan)))
        {
            var versions = same.OrderBy(version => VersionPreference.Rate(version, subscription.Download)).ToList();
            var isKnown = known.Contains(same.Key);
            if (!isKnown)
            {
                // The others would be saved as the same file.
                var best = versions[0];
                var replaced = versions.SelectMany(version => version.Entry.Replaces).ToList();
                var burnedIn = BurnedInSubtitleVariants.FindDuplicates(replaced);

                // The entries of MediathekView come last. They have lower resolutions, arte's versions only have the highest one.
                chosen.Add(best with
                {
                    Replaced = replaced,
                    Alternatives = versions.Skip(1)
                        .Select(version => TakePlace(version, best.Plan))
                        .Concat(replaced.Where(entry => !burnedIn.Contains(entry)).Select(entry => best with { Entry = entry }))
                        .Select(version => version with { Replaced = replaced })
                        .ToList(),
                });
            }

            existing.AddRange(versions.Skip(isKnown ? 0 : 1).Select(version => new ExistingVersion(version, ExistenceReason.SameSoundtrack, "another entry has the same soundtrack") { IsProcessed = isKnown }));
        }

        return new DuplicateCheck(plan.Key, chosen, existing);
    }

    // The other version is saved like the one it steps in for. But a cut of its own does not fit to the picture that is there.
    private static PlannedVersion TakePlace(PlannedVersion version, DownloadPlan best) => best.FileType == FileType.Audio && version.Plan.FileType != FileType.Audio
        ? version
        : version with { Plan = version.Plan with { FileType = best.FileType, IsMainVideo = best.IsMainVideo } };

    // The library takes a file without a language in its name for German, but the video that was loaded first can be in any
    // language. So such a file is only German if the file itself does not say otherwise.
    private async Task<string?> FindFileAsync(LocalEpisodeCache library, PlannedVersion version, HashSet<string> unreadable, CancellationToken cancellationToken)
    {
        var videoInfo = version.Plan.ToVideoInfo();
        var isGerman = videoInfo.Language == German;
        var programme = Programme.Of(version);
        var named = library.GetExistingFilePaths(videoInfo).Where(path => !isGerman || NamesGerman(path)).ToList();
        if (programme is null && named.Count > 0)
        {
            return named[0];
        }

        // Trying a file again for every language could take as long as the timeout each time.
        var unnamed = library.GetExistingFilePaths(videoInfo with { Language = German }).Where(path => !NamesGerman(path));
        foreach (var path in named.Concat(unnamed).Distinct().Where(path => !unreadable.Contains(path)).ToList())
        {
            var (metadata, isUnreadable) = await _metadataReader.TryReadAsync(path, cancellationToken).ConfigureAwait(false);
            if (isUnreadable)
            {
                unreadable.Add(path);
            }
            else if ((named.Contains(path) || (metadata?.HasLanguageOf(version) ?? isGerman))
                && !(programme is not null && Programme.Of(metadata)?.IsOther(programme) == true))
            {
                return path;
            }
        }

        return null;
    }

    private static bool NamesGerman(string path) => GermanName().IsMatch(path);

    // "Titel.deu.mkv", "Titel.deu.default.mka"
    [GeneratedRegex(@"\.deu(\.default)?\.[^.]+$", RegexOptions.IgnoreCase)]
    private static partial Regex GermanName();

    private static (string Language, bool AudioDescription, bool SignLanguage, bool ClearLanguage) GetSoundtrack(DownloadPlan plan) =>
        (plan.Language, plan.HasAudiodescription, plan.HasSignLanguage, plan.HasClearLanguage);

    /// <inheritdoc />
    public async Task<bool> IsInHistoryAsync(ResultItemDto entry, Guid subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(entry);

        foreach (var replaced in entry.Replaces)
        {
            if (await IsInHistoryAsync(replaced, subscriptionId).ConfigureAwait(false))
            {
                return true;
            }
        }

        // The ID can change when an entry is re-published or de-duplicated, but the address of the video stays the same. This
        // prevents extras and one-off (non-series) items from being downloaded again and again.
        return await _historyRepository.ContainsAsync(subscriptionId, entry.Id, entry.VideoUrls.Select(video => video.Url)).ConfigureAwait(false);
    }
}
