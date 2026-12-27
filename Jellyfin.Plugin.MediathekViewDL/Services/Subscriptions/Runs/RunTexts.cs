using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Jellyfin.Plugin.MediathekViewDL.Services.Duplicates;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;
using MediathekView.Api.Exceptions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;

/// <summary>
/// The reasons of a run in German, for the user. The log of the server has them in English.
/// </summary>
public static class RunTexts
{
    private const string Ard = "ARD";
    private const string Zdf = "ZDF";

    /// <summary>
    /// A version that was downloaded before.
    /// </summary>
    public const string InHistory = "Steht schon im Download-Verlauf";

    /// <summary>
    /// A version that only repeats another one.
    /// </summary>
    public const string BurnedInSubtitles = "Dieselbe Fassung gibt es auch ohne eingebrannte Untertitel";

    /// <summary>
    /// An entry whose video cannot be found at arte: it is gone, or was only announced.
    /// </summary>
    public const string NotAtArte = "Bei arte gibt es dazu gerade kein Video";

    /// <summary>
    /// A version whose subtitles could not be read.
    /// </summary>
    public const string NoSubtitlesFromArte = "Die Untertitel von arte lassen sich gerade nicht lesen, der nächste Lauf versucht es wieder";

    /// <summary>
    /// A file that is in the download queue from an earlier run.
    /// </summary>
    public const string Loading = "Ist schon in der Download-Warteschlange";

    /// <summary>
    /// An episode that is listed twice.
    /// </summary>
    public const string IsFallback = "Lädt schon von einem anderen Eintrag, dieser springt nur ein, wenn das scheitert";

    /// <summary>
    /// A video whose file name is needed for another language that still loads.
    /// </summary>
    public const string NameTaken = "Unter demselben Namen lädt noch eine andere Sprache, der nächste Lauf versucht es wieder";

    /// <summary>
    /// A version that has to go by a video which is still loading or cannot be read.
    /// </summary>
    public const string VideoNotReady = "Das Video dazu lädt noch oder lässt sich gerade nicht lesen, der nächste Lauf versucht es wieder";

    /// <summary>
    /// Names an episode or film so that the user can tell it from all others of the subscription.
    /// </summary>
    /// <param name="plan">The plan of one of its versions.</param>
    /// <returns>"S01E02 - Mörderische Zeiten".</returns>
    public static string TitleOf(DownloadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return EpisodeLabel.AddTo(plan.Title, plan.SeasonNumber, plan.EpisodeNumber, plan.AbsoluteEpisodeNumber, plan.PartNumber);
    }

    /// <summary>
    /// Tells that a programme has to wait, because its broadcaster was not asked about it or did not answer.
    /// </summary>
    /// <param name="broadcaster">The broadcaster, "arte", "ARD", "ZDF" or "KiKA".</param>
    /// <returns>The reason.</returns>
    public static string GetNoAnswer(string broadcaster) => $"{(broadcaster == Ard ? $"Die {Ard}" : broadcaster == Zdf ? $"Das {Zdf}" : broadcaster)} hat noch nicht geantwortet, der nächste Lauf versucht es wieder";

    /// <summary>
    /// Tells that a programme is not shown by day.
    /// </summary>
    /// <param name="broadcaster">The broadcaster.</param>
    /// <param name="age">How old one has to be.</param>
    /// <returns>The reason.</returns>
    public static string GetAgeRestricted(string broadcaster, int age) => $"Erst ab {age}: {WithArticle(broadcaster)} gibt die Sendung nur von {GetHour(age)} bis 6 Uhr frei, ein Lauf in dieser Zeit lädt sie";

    /// <summary>
    /// Tells that the versions of the broadcaster were put in place of an entry of MediathekView.
    /// </summary>
    /// <param name="broadcaster">The broadcaster.</param>
    /// <returns>The reason.</returns>
    public static string GetReplaced(string broadcaster) => $"Stattdessen zählen die Fassungen, die {WithArticle(broadcaster)} selbst nennt";

    /// <summary>
    /// Tells what to do about programmes that are not shown by day.
    /// </summary>
    /// <param name="broadcaster">The broadcaster.</param>
    /// <param name="ages">How old one has to be for each of them.</param>
    /// <returns>The hint.</returns>
    public static string GetAgeHint(string broadcaster, IReadOnlyCollection<int> ages) =>
        $"{(ages.Count == 1 ? "Eine Sendung" : $"{ages.Count} Sendungen")} ab {ages.Min()} übersprungen, {WithArticle(broadcaster)} gibt sie nur von {GetHour(ages.Max())} bis 6 Uhr frei. Die geplante Aufgabe „Mediathek Abo-Downloader“ muss in dieser Zeit laufen, z. B. um 23 Uhr.";

    /// <summary>
    /// Tells why the subscription does not want a version.
    /// </summary>
    /// <param name="skipped">The version.</param>
    /// <returns>The reason.</returns>
    public static string Of(SkippedVersion skipped)
    {
        ArgumentNullException.ThrowIfNull(skipped);

        return skipped.Reason switch
        {
            SkipReason.NoTitle => "Der Titel lässt sich nicht lesen",
            SkipReason.Weekday => "Lief an einem Wochentag, der im Abo nicht ausgewählt ist",
            SkipReason.AudioDescription => "Fassung mit Audiodeskription, im Abo ausgeschaltet",
            SkipReason.SignLanguage => "Fassung mit Gebärdensprache, im Abo ausgeschaltet",
            SkipReason.ClearLanguage => "Fassung mit klarer Sprache, im Abo ausgeschaltet",
            SkipReason.Language => $"Sprache ist im Abo nicht ausgewählt: {LanguageName.Get(skipped.Language ?? "und")}",
            SkipReason.NoEpisode => "Keine Folge, das Abo lädt nur Serien",
            SkipReason.Trailer => "Trailer, im Abo ausgeschaltet",
            SkipReason.Interview => "Interview, im Abo ausgeschaltet",
            SkipReason.Extra => "Extra, im Abo ausgeschaltet",
            _ => skipped.Text,
        };
    }

    /// <summary>
    /// Tells what a run decided about a version that is not missing.
    /// </summary>
    /// <param name="reason">The reason.</param>
    /// <returns>The decision.</returns>
    public static RunOutcome GetOutcome(ExistenceReason reason) => reason switch
    {
        ExistenceReason.SameSoundtrack => RunOutcome.Skipped,
        ExistenceReason.Unreadable => RunOutcome.Waiting,
        _ => RunOutcome.Existing,
    };

    /// <summary>
    /// Tells where a version already exists.
    /// </summary>
    /// <param name="existing">The version.</param>
    /// <returns>The reason.</returns>
    public static string Of(ExistingVersion existing)
    {
        ArgumentNullException.ThrowIfNull(existing);

        return existing.Reason switch
        {
            ExistenceReason.History => InHistory,
            ExistenceReason.Library => $"Datei ist schon da: {Path.GetFileName(existing.FilePath)}",
            ExistenceReason.SameSoundtrack => "Ein anderer Eintrag hat dieselbe Tonspur",
            ExistenceReason.Unreadable => "Eine vorhandene Datei lässt sich gerade nicht lesen, der nächste Lauf versucht es wieder",
            _ => existing.Text,
        };
    }

    /// <summary>
    /// Tells what went wrong.
    /// </summary>
    /// <param name="error">The error.</param>
    /// <returns>The error in German, as far as it is an expected one.</returns>
    public static string Of(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error switch
        {
            // Without an answer of the server, the code is 500, too.
            MediathekApiException { StatusCode: not HttpStatusCode.InternalServerError } answer => $"MediathekView antwortet mit Fehler {(int)answer.StatusCode}",
            MediathekException { InnerException: OperationCanceledException or TimeoutException } => "MediathekView antwortet nicht",
            MediathekConnectionException => "MediathekView ist nicht erreichbar",
            MediathekParsingException => "Die Antwort von MediathekView ist nicht lesbar",
            MediathekException => "Die Anfrage an MediathekView ist fehlgeschlagen, Näheres steht im Server-Log",
            _ => $"Unerwarteter Fehler, Näheres steht im Server-Log: {error.Message}",
        };
    }

    /// <summary>
    /// Tells why there is no job.
    /// </summary>
    /// <param name="result">The result without a job.</param>
    /// <returns>The reason.</returns>
    public static string Of(JobResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Failure switch
        {
            JobFailure.NoPath => "Dafür ist kein Ordner eingestellt",
            JobFailure.NoVideoUrl => "Keine Videoadresse passt zu den Qualitätseinstellungen",
            JobFailure.VideoNotReady => VideoNotReady,
            _ => result.Text ?? "Unbekannter Fehler",
        };
    }

    private static string WithArticle(string broadcaster) => broadcaster == Ard ? $"die {Ard}" : broadcaster == Zdf ? $"das {Zdf}" : broadcaster;

    // What the ZDF names. The others only do this for 16.
    private static int GetHour(int age) => age switch
    {
        < 16 => 20,
        < 18 => 22,
        _ => 23,
    };
}
