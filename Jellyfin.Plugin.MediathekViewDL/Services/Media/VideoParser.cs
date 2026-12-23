using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Helper class for parsing video information from media titles.
/// </summary>
public partial class VideoParser : IVideoParser
{
    private readonly ILogger<VideoParser> _logger;
    private readonly ILanguageDetectionService _languageDetectionService;

    // Regex for Audiodescription and Sign Language
    private readonly Regex _adRegex;
    private readonly Regex _gsRegex;
    private readonly Regex _clearLangRegex;
    private readonly Regex _trailerRegex;
    private readonly Regex _interviewRegex;

    // Regex for Number Parsing
    private readonly List<Regex> _seasonEpisodePatterns;
    private readonly List<Regex> _partPatterns;
    private readonly List<Regex> _absoluteNumberingPatterns;
    private readonly List<Regex> _namedEpisodePatterns;
    private readonly List<Regex> _seasonOnlyPatterns;
    private readonly Regex _dateRegex;
    private readonly Regex _aboutAnotherEpisodeRegex;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoParser"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="languageDetectionService">The language detection service.</param>
    public VideoParser(ILogger<VideoParser> logger, ILanguageDetectionService languageDetectionService)
    {
        _logger = logger;
        _languageDetectionService = languageDetectionService;

        // Compile regex for Audiodescription
        _adRegex = BuildPattern(@"\b(AD|Audiodeskription|Hörfassung)\b");

        // Compile regex for Sign Language
        _gsRegex = BuildPattern(@"\b(GS|Gebärdensprache|Gebärdendolmetscher)\b");

        // Compile regex for ClearLanguage / Klare Sprache
        _clearLangRegex = BuildPattern(@"\b(Video in )?klarer? Sprache\b");

        // Compile regex for Trailer ("Trailer.AT" is a series, but "Trailer.deu" the end of a file name)
        _trailerRegex = BuildPattern(@"(?:\bTrailer\b(?!\.AT\b))|^(?:Darum geht's)|(?:Darum geht's)$");

        // Compile regex for Interview
        _interviewRegex = BuildPattern(@"\b(Interview)\b");

        // Compile regex for Date (DD.MM.YYYY or D.M.YY)
        _dateRegex = BuildPattern(@"\b\d{1,2}\.\d{1,2}\.\d{2,4}\b");

        // Compile regex patterns for Normal Numbering (SXXEXX, SXX/EXX, Staffel X Episode Y, (SXX/EXX), (Staffel X, Folge Y))
        // Not "1x05": no broadcaster writes it, their titles have "3x3 Basketball" and "4x100 m" instead.
        _seasonEpisodePatterns = BuildPatterns([
            // "S" only on its own: "To The Games 2026 Folge 6" is not season 2026
            @"(Staffel|Season|(?<!\p{L})S)[\s/,_]?(?<season>\d+)[\s/,_]{0,3}(Episode|Folge|E)[\s/,_]?(?<episode>\d+)",
        ]);

        // Compile regex patterns for the part of an episode, only used next to season and episode
        _partPatterns = BuildPatterns([
            // "Der Weg zurück (2)" - One digit, larger numbers count through all seasons.
            // "Finja (5), entführt" is no part: the sentence goes on.
            @"\(\s*(?<part>[1-9])\s*\)(?!\s*[,\w])",
            // "Der Weg zurück - part2" - The plugin's own file names
            @"\bpart(?<part>[1-9])\b",
        ]);

        // What stands in front of the number of another episode: "Interview zu Folge 123", "Rückblick: Folge 123",
        // "Outtakes | Folge 123". File names have "Rückblick_ Folge 123" and "Outtakes _ Folge 123".
        // "Making of - Folge 1" is an episode of its own.
        const string AboutAnotherEpisode = @"\b(?:zu|zur|aus|(?:Making[- ]of|Rückblick|Vorschau)[:_]?|Outtakes\s*[|:_]?)\s+";

        // Outtakes can have a number, "Outtakes (1)", but are never the first episode.
        _aboutAnotherEpisodeRegex = BuildPattern(AboutAnotherEpisode + @"Folge\s*\d|\bOuttakes\b");

        // "Folge 123", also as "Folge 123_ Titel" in a file name, where "_" replaces the colon
        const string NamedEpisode = "(?<!" + AboutAnotherEpisode + @")(?:Folge\s*(?<absolute>\d+)(?![\p{L}\d]))";
        _namedEpisodePatterns = BuildPatterns([NamedEpisode]);

        // Compile regex patterns for Absolute Numbering (Folge ZZZ, (ZZZ), ZZZ.)
        _absoluteNumberingPatterns = BuildPatterns([
            // "123. " - Number at start
            @"^\s*(?<absolute>\d+)\.\s*",
            NamedEpisode,
            // "(123)" - Number inside brackets
            @"(?<=\()\s*(?<absolute>\d+)\s*(?=\))",
        ]);

        // Compile regex patterns for Season Only Numbering
        _seasonOnlyPatterns = BuildPatterns(
        [
            @"(?:^|\s)(?:Staffel|Season)\s*(?<season>\d+)\b",
            // "(S1)"
            @"[\(\[]S(?<season>\d+)[\)\]]",
        ]);
    }

    /// <summary>
    /// Parses video information (season, episode, title, language, features) from a given media title.
    /// </summary>
    /// <param name="topic">The name of the topic the Video belongs to.</param>
    /// <param name="mediaTitle">The title of the media item from the API.</param>
    /// <returns>An <see cref="VideoInfo"/> object if parsing is successful, otherwise null.</returns>
    public VideoInfo? ParseVideoInfo(string? topic, string mediaTitle)
    {
        var ctx = new ParsingContext(mediaTitle, topic ?? string.Empty);

        // Language Detection
        var languageDetectionResult = _languageDetectionService.DetectLanguage(mediaTitle);
        ctx.Result.Language = languageDetectionResult.LanguageCode;
        ctx.UpdateTitle(languageDetectionResult.CleanedTitle);

        // Read Bool Flags
        CheckFlag(ctx, _adRegex, v => v.HasAudiodescription = true);
        CheckFlag(ctx, _gsRegex, v => v.HasSignLanguage = true);
        CheckFlag(ctx, _clearLangRegex, v => v.HasClearLanguage = true);
        CheckFlag(ctx, _trailerRegex, v => v.IsTrailer = true, updateTitle: false);
        CheckFlag(ctx, _interviewRegex, v => v.IsInterview = true, updateTitle: false);

        if (ctx.Result.IsTrailer)
        {
            ReadTrailerSeason(ctx);
            ctx.FinalizeTitle();
            return ctx.Result;
        }

        // Season Episode Parsing (Normal Season/Episode)
        TryExtractPattern(ctx, _seasonEpisodePatterns, (collection, info) =>
        {
            if (int.TryParse(collection["season"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int season) &&
                int.TryParse(collection["episode"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int episode))
            {
                info.SeasonNumber = season;
                info.EpisodeNumber = episode;
                info.IsShow = true;
            }
        });

        if (ctx.Result.HasSeasonEpisodeNumbering)
        {
            TryExtractPattern(ctx, _partPatterns, (collection, info) =>
                info.PartNumber = int.Parse(collection["part"].Value, CultureInfo.InvariantCulture));
        }

        // Any other number in an interview or in a video about an episode means something else:
        // "Interview mit Fred Zinnemann (1961)", "Behind the Scenes zu Folge 446 (2)".
        var isAboutSomething = ctx.Result.IsInterview || _aboutAnotherEpisodeRegex.IsMatch(ctx.CurrentTitle);
        TryExtractPattern(ctx, isAboutSomething ? _namedEpisodePatterns : _absoluteNumberingPatterns, (collection, info) =>
        {
            if (int.TryParse(collection["absolute"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int absolute))
            {
                info.AbsoluteEpisodeNumber = absolute;
                info.IsShow = true;
            }
        });

        // Season Only Detection (if not already found)
        if (!ctx.Result.SeasonNumber.HasValue)
        {
            TryExtractPattern(ctx, _seasonOnlyPatterns, (collection, info) =>
            {
                if (int.TryParse(collection["season"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int season))
                {
                    info.SeasonNumber = season;
                    info.IsShow = true;
                }
            });
        }

        // "tagesschau 20:00 Uhr, 06.01.2026" is an episode, an interview from that day is an extra.
        if (!ctx.Result.IsShow && !ctx.Result.IsInterview)
        {
            CheckFlag(ctx, _dateRegex, v => v.IsShow = true, false);
        }

        ctx.FinalizeTitle();
        return ctx.Result;
    }

    /// <summary>
    /// Helper method to remove a detected tag and its surrounding delimiters from the title.
    /// </summary>
    /// <param name="title">The original title string.</param>
    /// <param name="tagToRemove">The exact string value of the tag that was matched.</param>
    /// <returns>The title with the tag and its delimiters removed.</returns>
    private static string CleanTagFromTitle(string title, string tagToRemove)
    {
        // This regex looks for the exact tag and removes it along with surrounding delimiters (paren, brackets, spaces).
        string pattern = @$"\s*([\(\[])?\s*{Regex.Escape(tagToRemove)}\s*([\)\]])?\s*";
        string cleaned = Regex.Replace(title, pattern, " ", RegexOptions.IgnoreCase);

        // Collapse multiple spaces and trim
        return Regex.Replace(cleaned, @"\s{2,}", " ")
            .Trim();
    }

    // An episode counter or punctuation, but no word and no other number: "(6/8)", "!".
    // File names have "(6_8)" instead, which the cleanup turns into "(6 8)".
    [GeneratedRegex(@"^(?:\(\s*\d{1,3}\s*[/_ ]\s*\d{1,3}\s*\)|[^\p{L}\p{N}])+$")]
    private static partial Regex NothingButCounter();

    // Dates, times and parts, which programmes without a title of their own have in common:
    // "24. Dezember", "vom 1.6.2026", "18.00 Uhr", "Teil 4693", "2026/2027", "Trailer".
    [GeneratedRegex(
        @"^(?:\d|vom|am|um|uhr|teil|part|trailer|januar|februar|märz|april|mai|juni|juli|august|september|oktober|november|dezember|(?:mon|diens|donners|frei|sams|sonn)tag|mittwoch|[^\p{L}\p{N}])+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NothingButDateOrPart();

    private List<Regex> BuildPatterns([StringSyntax(StringSyntaxAttribute.Regex)] IEnumerable<string> patternStrings)
    {
        return patternStrings.Select(BuildPattern).ToList();
    }

    private Regex BuildPattern([StringSyntax(StringSyntaxAttribute.Regex)] string pattern)
    {
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    }

    private void CheckFlag(ParsingContext ctx, Regex regex, Action<VideoInfo> setter, bool updateTitle = true)
    {
        var match = regex.Match(ctx.CurrentTitle);
        if (match.Success)
        {
            setter(ctx.Result);
            if (updateTitle)
            {
                ctx.UpdateTitle(CleanTagFromTitle(ctx.CurrentTitle, match.Value));
            }
        }
    }

    /// <summary>
    /// Reads the season a trailer belongs to. Everything else in its title names what it advertises:
    /// "Trailer zur Folge 1159: Kleine Risse (S29/E29)" is not episode 29 and must not take its place.
    /// </summary>
    /// <param name="ctx">The parsing context of a trailer.</param>
    private void ReadTrailerSeason(ParsingContext ctx)
    {
        void ApplySeason(GroupCollection groups, VideoInfo info)
        {
            if (int.TryParse(groups["season"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int season))
            {
                info.SeasonNumber = season;
            }
        }

        if (TryExtractPattern(ctx, _seasonEpisodePatterns, ApplySeason))
        {
            return;
        }

        // "Trailer: Babylon Berlin Staffel 5" keeps the season in the title, it tells the trailers apart.
        var match = _seasonOnlyPatterns.Select(p => p.Match(ctx.CurrentTitle)).FirstOrDefault(m => m.Success);
        if (match is not null)
        {
            ApplySeason(match.Groups, ctx.Result);
        }
    }

    private bool TryExtractPattern(
        ParsingContext ctx,
        IEnumerable<Regex> patterns,
        Action<GroupCollection, VideoInfo> applyResult)
    {
        foreach (var pattern in patterns)
        {
            var match = pattern.Match(ctx.CurrentTitle);
            if (match.Success)
            {
                // Apply Changes defined in action.
                applyResult(match.Groups, ctx.Result);

                // Alwas update the title
                ctx.UpdateTitle(CleanTagFromTitle(ctx.CurrentTitle, match.Value));
                return true; // Erfolg: Suche für diese Kategorie beenden
            }
        }

        return false;
    }

    private sealed class ParsingContext
    {
        public ParsingContext(string originalTitle, string topic)
        {
            Result = new VideoInfo { Title = originalTitle, Topic = topic };
            CurrentTitle = originalTitle;
            Topic = topic;
        }

        public VideoInfo Result { get; }

        public string CurrentTitle { get; private set; }

        public string Topic { get; }

        public void UpdateTitle(string newTitle) => CurrentTitle = newTitle;

        public void FinalizeTitle()
        {
            // Final title cleanup (topic removal, general cleanup)
            var cleaned = CleanUp(CurrentTitle);
            if (TryRemoveTopic(out var remaining))
            {
                remaining = CleanUp(remaining);

                // "Teamgeist - Unser Weg (6/8)": without the series name only "(6/8)" is left, the
                // same file name as for every other series. The name is the only title there is.
                // Episodes have a folder of their own, there "22.02.2026" is a fine title.
                var isNoTitle = NothingButCounter().IsMatch(remaining) || (!Result.IsShow && NothingButDateOrPart().IsMatch(remaining));
                cleaned = isNoTitle ? cleaned : remaining;
            }

            Result.Title = string.IsNullOrWhiteSpace(cleaned) ? Result.Title : cleaned;
        }

        /// <summary>
        /// Removes the series name from the start of the title, if it is set apart from the rest.
        /// </summary>
        private bool TryRemoveTopic(out string remaining)
        {
            remaining = string.Empty;
            var topic = Topic.Trim();
            if (topic.Length == 0 || !CurrentTitle.StartsWith(topic, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var rest = CurrentTitle.Substring(topic.Length);

            // "Krause" is not the series name in "Krauses Fest".
            if (rest.Length > 0 && char.IsLetterOrDigit(rest[0]) && char.IsLetterOrDigit(topic[^1]))
            {
                return false;
            }

            // Movies and single programmes of all subscriptions share a folder. "Riverboat vom 11. Dezember"
            // is one title there, and "vom 11. Dezember" the name of other programmes, too.
            var next = rest.TrimStart();
            if (!Result.IsShow && next.Length > 0 && next.Length < rest.Length && char.IsLetterOrDigit(next[0]))
            {
                return false;
            }

            // Manually trim start chars that match [\s:_-]
            remaining = rest.TrimStart(' ', '\t', ':', '_', '-');
            return true;
        }

        private string CleanUp(string title)
        {
            // General cleanup for episode title
            // Remove date patterns like "· 13.06.13 |" only if we have other numbering
            if (Result.HasSeasonEpisodeNumbering || Result.HasAbsoluteNumbering)
            {
                title = Regex.Replace(title, @"\s*[\·\|\-]\s*\d{2}\.\d{2}\.\d{2,4}\s*[\·\|\-]?\s*", " ", RegexOptions.IgnoreCase);
            }

            // Remove "Folge NNN: " prefix for normal numbering and similar prefixes
            title = Regex.Replace(title, @"^(?:Folge\s*\d+:\s*)", string.Empty, RegexOptions.IgnoreCase);
            // Less aggressive period/underscore replacement
            title = Regex.Replace(title, @"(_+|\.{2,})", " ");
            // Remove trailing dashes and colons, and leading/trailing spaces
            title = Regex.Replace(title, @"^[\s\-:–\|·]+|[\s\-:–\|·]+$", string.Empty);
            // Collapse multiple spaces
            return Regex.Replace(title, @"\s{2,}", " ").Trim();
        }
    }
}
