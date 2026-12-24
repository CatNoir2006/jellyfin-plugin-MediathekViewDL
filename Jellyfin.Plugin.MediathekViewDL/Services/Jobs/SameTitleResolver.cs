using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <inheritdoc />
public partial class SameTitleResolver : ISameTitleResolver
{
    // How many programmes of a broadcaster can have the same title, date and time.
    private const int MaxCount = 20;

    private readonly IFileNameBuilderService _fileNameBuilder;
    private readonly IEmbeddedMetadataReader _metadataReader;
    private readonly IDownloadQueueManager _queue;

    /// <summary>
    /// Initializes a new instance of the <see cref="SameTitleResolver"/> class.
    /// </summary>
    /// <param name="fileNameBuilder">The file name builder service.</param>
    /// <param name="metadataReader">Reads which programme a file is.</param>
    /// <param name="queue">Knows which videos are still loading.</param>
    public SameTitleResolver(IFileNameBuilderService fileNameBuilder, IEmbeddedMetadataReader metadataReader, IDownloadQueueManager queue)
    {
        _fileNameBuilder = fileNameBuilder;
        _metadataReader = metadataReader;
        _queue = queue;
    }

    private enum Owner
    {
        Nobody,
        AnotherProgramme,
        Unknown,
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannedVersion>?> ResolveAsync(IReadOnlyList<PlannedVersion> versions, DownloadContext context, IDictionary<string, Programme> taken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(taken);

        // The German page comes first, see GroupMerger. Those of the other languages can have dates of their own.
        if (versions.Count == 0 || Programme.Of(versions[0]) is not { } programme)
        {
            return versions;
        }

        // The first one that is free. If the versions go by a video that is there, that is its name.
        foreach (var addition in GetAdditions(versions[0], programme))
        {
            var named = versions.Select(version => version.WithPlan(plan => plan.AddToTitle(addition))).ToList();
            if (GetPath(named[0].Plan.ToMainVideo(), context) is not { } video)
            {
                return versions;
            }

            var name = Path.ChangeExtension(video, null);
            switch (await FindOwnerAsync(name, video, named, context, programme, taken, cancellationToken).ConfigureAwait(false))
            {
                case Owner.Nobody:
                    taken.TryAdd(name, programme);
                    return named;
                case Owner.Unknown:
                    return null;
            }
        }

        return null;
    }

    private static List<string> GetAdditions(PlannedVersion version, Programme programme)
    {
        var additions = new List<string> { string.Empty };
        var isKnown = version.Entry.Timestamp > DateTimeOffset.UnixEpoch;
        var date = BroadcastTime.ToGermanDate(version.Entry.Timestamp);
        var withDate = isKnown && !version.Plan.Title.Contains(date, StringComparison.Ordinal) ? $" - {date}" : string.Empty;
        if (withDate.Length > 0)
        {
            additions.Add(withDate);
        }

        // Several episodes of a series can be there at once.
        if (programme.IsArte)
        {
            additions.Add($"{withDate} ({programme.Number})");
            return additions;
        }

        var time = BroadcastTime.ToGermanTime(version.Entry.Timestamp).ToString("HH-mm", CultureInfo.InvariantCulture);
        if (isKnown && !version.Plan.Title.Contains(time, StringComparison.Ordinal))
        {
            additions.Add(withDate.Length > 0 ? $"{withDate} {time}" : $" - {time}");
        }

        // Without a number, nothing else is left.
        additions.AddRange(Enumerable.Range(2, MaxCount - 1).Select(count => $"{withDate} ({count})"));
        return additions;
    }

    // What can follow the title: "Titel.mkv", "Titel.fra.mkv", "Titel.[AD].deu.default.mka", "Titel [DGS].deu.mkv", "Titel.deu.strm"
    [GeneratedRegex(@"^([. ]\[(AD|DGS|KS)\])*(\.[a-z]{2,3})?(\.default)?\.(mkv|mka|strm)$")]
    private static partial Regex Ending();

    private string? GetPath(DownloadPlan plan, DownloadContext context)
    {
        var paths = _fileNameBuilder.GenerateDownloadPaths(plan, context);
        return paths.IsValid ? paths.MainFilePath : null;
    }

    private async Task<Owner> FindOwnerAsync(
        string name,
        string video,
        List<PlannedVersion> versions,
        DownloadContext context,
        Programme programme,
        IDictionary<string, Programme> taken,
        CancellationToken cancellationToken)
    {
        if (taken.TryGetValue(name, out var planned) && planned.IsOther(programme))
        {
            return Owner.AnotherProgramme;
        }

        // The files these versions can be saved as. A soundtrack can also become a whole video, if its length does not fit.
        var targets = versions
            .SelectMany(version => new[] { version.Plan, version.Plan with { FileType = version.Plan.FileType == FileType.Strm ? FileType.Strm : FileType.Video, IsMainVideo = false } })
            .Select(plan => GetPath(plan, context))
            .OfType<string>()
            .Prepend(video)
            .Distinct()
            .ToList();

        // The soundtracks of other broadcasters do not have to wait for the video.
        if (programme.IsArte && targets.Exists(_queue.IsPending))
        {
            return Owner.Unknown;
        }

        // Next to the video of this programme, others only matter if they are in the way. Without it, all of them do: Jellyfin
        // would take the soundtrack another programme left behind for one of this video.
        var files = File.Exists(video) ? targets.Where(File.Exists).ToList() : FindFiles(name);
        foreach (var file in files)
        {
            var (metadata, isUnreadable) = await _metadataReader.TryReadAsync(file, cancellationToken).ConfigureAwait(false);
            if (isUnreadable)
            {
                return Owner.Unknown;
            }

            if (Programme.Of(metadata)?.IsOther(programme) == true)
            {
                return Owner.AnotherProgramme;
            }
        }

        return Owner.Nobody;
    }

    private static List<string> FindFiles(string name)
    {
        var (directory, title) = (Path.GetDirectoryName(name), Path.GetFileName(name));
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, title + "*").Where(file => Ending().IsMatch(Path.GetFileName(file)[title.Length..])).Order(StringComparer.Ordinal).ToList()
            : [];
    }
}
