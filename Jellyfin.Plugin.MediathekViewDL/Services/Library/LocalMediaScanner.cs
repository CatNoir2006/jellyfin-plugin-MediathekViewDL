using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Library;

/// <summary>
/// Service to scan local directories for existing episodes.
/// </summary>
public partial class LocalMediaScanner : ILocalMediaScanner
{
    private readonly ILogger<LocalMediaScanner> _logger;
    private readonly IVideoParser _videoParser;

    // Supported video extensions
    private readonly string[] _videoExtensions = [".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".strm", ".mka", ".webm"];

    // Supported subtitle extensions
    private readonly string[] _subtitleExtensions = [".vtt", ".ttml", ".srt"];

    // Supported info extensions
    private readonly string[] _infoExtensions = [".txt", ".nfo"];

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalMediaScanner"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="videoParser">The video parser.</param>
    public LocalMediaScanner(ILogger<LocalMediaScanner> logger, IVideoParser videoParser)
    {
        _logger = logger;
        _videoParser = videoParser;
    }

    /// <inheritdoc />
    public LocalEpisodeCache ScanDirectory(string directoryPath, string seriesName)
    {
        return ScanDirectoryInternal(directoryPath, seriesName).EpisodeCache;
    }

    /// <inheritdoc />
    public LocalScanResult ScanSubscriptionDirectory(string directoryPath, string seriesName)
    {
        return ScanDirectoryInternal(directoryPath, seriesName);
    }

    // "S01E01 - Titel.eng.mka", "S01E01 - Titel.deu.default.mka"
    [GeneratedRegex(@"\.(?<code>[a-z]{2,3})(?:\.default)?(?<extension>\.[^.]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LanguageSuffix();

    // The plugin's own file names for absolute numbers: "005 - Titel"
    [GeneratedRegex(@"^(?<absolute>\d{3,9}) - (?<title>.+)$")]
    private static partial Regex OwnAbsoluteName();

    /// <summary>
    /// Parses a file name, including the markers the plugin writes for versions of an episode:
    /// "S01E01 - Titel.[AD].deu.mka".
    /// </summary>
    private VideoInfo? ParseFileName(string seriesName, string fileName, out string? absoluteTitle)
    {
        absoluteTitle = null;

        // "_" stands for a character that is not allowed in file names: "Trailer_ Der Anfang (S01_E02)". The parser
        // reads titles, and to a regular expression "_" is a letter, so it did not find the word "Trailer".
        var title = Path.GetFileNameWithoutExtension(fileName).Replace('_', ' ');
        var videoInfo = _videoParser.ParseVideoInfo(seriesName, title);
        if (videoInfo == null)
        {
            return null;
        }

        // The parser reads titles, where a bare number at the start means nothing. A number it found
        // further back, like the "(2)" in "005 - Titel (2)", is part of the title.
        var ownName = OwnAbsoluteName().Match(Path.GetFileNameWithoutExtension(fileName));
        if (ownName.Success && !videoInfo.HasSeasonEpisodeNumbering)
        {
            videoInfo.AbsoluteEpisodeNumber = int.Parse(ownName.Groups["absolute"].Value, CultureInfo.InvariantCulture);
            videoInfo.IsShow = true;
            absoluteTitle = ownName.Groups["title"].Value;
        }

        videoInfo.Language = ReadLanguageSuffix(fileName) ?? videoInfo.Language;

        // The parser knows "[AD]", but not these two: broadcasters write them out.
        videoInfo.HasSignLanguage |= fileName.Contains("[DGS]", StringComparison.OrdinalIgnoreCase);
        videoInfo.HasClearLanguage |= fileName.Contains("[KS]", StringComparison.OrdinalIgnoreCase);
        return videoInfo;
    }

    /// <summary>
    /// Reads the language from the end of a file name. It decides over the title, where "(Originalversion)"
    /// does not say which language that is.
    /// </summary>
    private string? ReadLanguageSuffix(string fileName)
    {
        var suffix = LanguageSuffix().Match(fileName);
        if (!suffix.Success)
        {
            return null;
        }

        // Written for an original version of unknown language, but no language the parser could know.
        var code = suffix.Groups["code"].Value.ToLowerInvariant();
        if (code == "und")
        {
            return "und";
        }

        // In names from elsewhere, two letters are often something else: "sd" is a resolution, "hr" a
        // broadcaster and "da" a word. Sound and stream files are the plugin's own, there it is a language.
        var isOwnFile = fileName.EndsWith(".mka", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);
        if (code.Length == 2 && code is not ("de" or "en" or "fr") && !isOwnFile)
        {
            return null;
        }

        // The parser recognizes the code only in front of a file extension, and takes anything unknown for German.
        var language = _videoParser.ParseVideoInfo(string.Empty, $"Titel.{suffix.Groups["code"].Value}{suffix.Groups["extension"].Value}")?.Language;
        return language == "deu" ? null : language;
    }

    private LocalScanResult ScanDirectoryInternal(string directoryPath, string seriesName)
    {
        var result = new LocalScanResult();

        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            _logger.LogDebug("Directory does not exist or is invalid: {Path}", directoryPath);
            return result;
        }

        try
        {
            _logger.LogInformation("Scanning local directory: {Path}", directoryPath);

            var files = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories).ToList();

            foreach (var file in files)
            {
                var extension = Path.GetExtension(file).ToLowerInvariant();

                if (_videoExtensions.Contains(extension))
                {
                    var videoInfo = ParseFileName(seriesName, Path.GetFileName(file), out var absoluteTitle);
                    result.Files.Add(new ScannedFile
                    {
                        FilePath = file,
                        Type = extension == ".strm" ? FileType.Strm : FileType.Video,
                        VideoInfo = videoInfo
                    });

                    if (videoInfo != null)
                    {
                        if ((videoInfo.SeasonNumber.HasValue && videoInfo.EpisodeNumber.HasValue) || videoInfo.AbsoluteEpisodeNumber.HasValue)
                        {
                            result.EpisodeCache.Add(videoInfo, file, absoluteTitle);
                        }
                    }
                }
                else if (_subtitleExtensions.Contains(extension))
                {
                    result.Files.Add(new ScannedFile
                    {
                        FilePath = file,
                        Type = FileType.Subtitle
                    });
                }
                else if (_infoExtensions.Contains(extension))
                {
                    result.Files.Add(new ScannedFile
                    {
                        FilePath = file,
                        Type = FileType.Info
                    });
                }
            }

            _logger.LogInformation(
                "Scan complete. Found {Total} total files, {SECount} S/E episodes and {AbsCount} absolute numbered episodes.",
                result.Files.Count,
                result.EpisodeCache.SeasonEpisodeCount,
                result.EpisodeCache.AbsoluteEpisodeCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error scanning directory: {Path}", directoryPath);
        }

        return result;
    }
}
