using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Broadcasters.Api.Arte;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Grouping;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <inheritdoc />
public partial class KnownVideoFinder : IKnownVideoFinder
{
    private const string Extension = ".mkv";

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IFileNameBuilderService _fileNameBuilder;
    private readonly IEmbeddedMetadataReader _metadataReader;

    /// <summary>
    /// Initializes a new instance of the <see cref="KnownVideoFinder"/> class.
    /// </summary>
    /// <param name="historyRepository">Knows what was downloaded under the same key.</param>
    /// <param name="fileNameBuilder">The file name builder service.</param>
    /// <param name="metadataReader">Reads the language of a video.</param>
    public KnownVideoFinder(IDownloadHistoryRepository historyRepository, IFileNameBuilderService fileNameBuilder, IEmbeddedMetadataReader metadataReader)
    {
        _historyRepository = historyRepository;
        _fileNameBuilder = fileNameBuilder;
        _metadataReader = metadataReader;
    }

    /// <inheritdoc />
    public async Task<string?> FindAsync(DuplicateCheck check, Guid subscriptionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);

        // A key the plugin made up is another one in every run. But if the ARD named the versions, those that are already there still
        // have their entry, and the video can be elsewhere: only now it is known to be a film.
        var isDerived = check.Key.Origin == GroupKeyOrigin.Derived;
        var entries = isDerived ? check.Existing.Select(existing => existing.Version.Entry).SelectMany(entry => entry.Replaces.Append(entry)).Select(entry => entry.Id).ToHashSet() : [];
        if (check.Missing.Count == 0 || (isDerived && entries.Count == 0))
        {
            return null;
        }

        var today = _fileNameBuilder.GenerateDownloadPaths(check.Missing[0].Plan.ToMainVideo(), DownloadContext.Subscription).MainFilePath;

        // A sound needs a video next to it, a further video can also be the first one with this name.
        var needsVideo = check.Missing.Any(version => version.Plan.FileType == FileType.Video);
        var programme = Programme.Of(check.Missing[0]);
        string? known = null;
        var files = await (isDerived ? _historyRepository.GetVideosAsync(subscriptionId, entries) : _historyRepository.GetVideosAsync(subscriptionId, check.Key)).ConfigureAwait(false);

        // Always in the same order, otherwise the languages would come once more next to another video.
        foreach (var file in files.OrderBy(file => file.Path!.Length).ThenBy(file => file.Path, StringComparer.Ordinal))
        {
            var path = file.Path!;
            if (!File.Exists(path))
            {
                continue;
            }

            if (path == today)
            {
                return null;
            }

            var video = await GetMainVideoAsync(path, file.Version?.Language, programme, needsVideo, cancellationToken).ConfigureAwait(false);
            if (video == today)
            {
                return null;
            }

            known ??= video;
        }

        return known;
    }

    // Null if nothing can go by the file.
    private async Task<string?> GetMainVideoAsync(string path, string? language, Programme? programme, bool needsVideo, CancellationToken cancellationToken)
    {
        // Files the plugin found in the library can have any name, but all others would get a clean one next to it.
        var name = Path.GetFileNameWithoutExtension(path);
        if (Path.GetExtension(path) != Extension || _fileNameBuilder.SanitizeFileName(name) != name || OtherPicture().IsMatch(name))
        {
            return null;
        }

        // Next to "Titel.fra.mkv", the main video is "Titel.mkv".
        if (language is { Length: > 0 } && name.EndsWith("." + language, StringComparison.Ordinal))
        {
            var main = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name[..^(language.Length + 1)] + Extension);
            if (File.Exists(main))
            {
                path = main;
            }
            else if (needsVideo)
            {
                return main;
            }
        }

        // Earlier versions of the plugin noted the video of another programme with the same title.
        var (metadata, isUnreadable) = await _metadataReader.TryReadAsync(path, cancellationToken).ConfigureAwait(false);
        if (programme is not null && Programme.Of(metadata)?.IsOther(programme) == true)
        {
            return null;
        }

        // Without a note it would count as German, and the German version would never be loaded.
        return isUnreadable || metadata?.Language is { Length: > 0 } || ArteVersion.Parse(metadata?.DownloadUrl) is not null ? path : null;
    }

    // Of what was taken over from earlier versions of the plugin, only the name tells it.
    [GeneratedRegex(@"\[(AD|DGS|KS)\](\.[a-z]{2,3})?$")]
    private static partial Regex OtherPicture();
}
