using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MediathekViewDL.Api.Controller;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Jobs;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller.Library;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// Pins down what the whole processing chain makes of real MediathekView entries: target path, title,
/// season and episode. Runs the raw API response through the real services; only the network, the
/// database, ffmpeg and the queue are replaced.
/// </summary>
/// <remarks>
/// Every <c>GoldenData/*.json</c> holds entries as the API returned them plus the subscriptions to try
/// them with, and the <c>.expected.txt</c> next to it the result. That file describes the current
/// behaviour, not necessarily the desired one. After an intended change, run the tests once with the
/// environment variable <c>UPDATE_GOLDEN=1</c> and review the diff of the expected files.
/// </remarks>
public class GoldenTests
{
    private const string UpdateVariable = "UPDATE_GOLDEN";

    private static readonly JsonSerializerOptions _jsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly Mock<IDownloadQueueManager> _queueMock = new();
    private readonly FakeApiHandler _apiHandler = new();
    private readonly MediathekViewApiClient _apiClient;
    private readonly SubscriptionProcessor _processor;
    private readonly DownloadsController _controller;
    private DownloadJob? _queuedJob;

    public GoldenTests()
    {
        var configuration = new PluginConfiguration
        {
            Paths =
            {
                DefaultSubscriptionShowPath = "/abo/serien",
                DefaultSubscriptionMoviePath = "/abo/filme",
                DefaultManualShowPath = "/manuell/serien",
                DefaultManualMoviePath = "/manuell/filme",
            },
            Download = { MinFreeDiskSpaceBytes = 0 },
        };
        var configurationMock = new Mock<IConfigurationProvider>();
        configurationMock.Setup(x => x.Configuration).Returns(configuration);
        configurationMock.Setup(x => x.ConfigurationOrNull).Returns(configuration);

        _queueMock
            .Setup(x => x.QueueJob(It.IsAny<DownloadJob>(), It.IsAny<Guid?>()))
            .Callback((DownloadJob job, Guid? _) => _queuedJob = job);

        var ffmpeg = Mock.Of<IFFmpegService>();
        var history = Mock.Of<IDownloadHistoryRepository>();
        var optionsMonitor = Mock.Of<IOptionsMonitor<MediathekViewApiClientOptions>>(m => m.CurrentValue == new MediathekViewApiClientOptions());
        var videoParser = new VideoParser(Mock.Of<ILogger<VideoParser>>(), new LanguageDetectionService());
        var fileNameBuilder = new FileNameBuilderService(Mock.Of<ILogger<FileNameBuilderService>>(), configurationMock.Object, Mock.Of<ILibraryManager>());
        var qualitySelector = new VideoQualitySelector(Mock.Of<ILogger<VideoQualitySelector>>(), ffmpeg);

        _apiClient = new MediathekViewApiClient(new HttpClient(_apiHandler), Mock.Of<ILogger<MediathekViewApiClient>>(), optionsMonitor);
        _processor = SubscriptionProcessorFactory.Create(
            _apiClient,
            videoParser,
            configurationMock.Object,
            fileNameBuilder: fileNameBuilder,
            history: history,
            queue: _queueMock.Object,
            qualitySelector: qualitySelector);
        _controller = new DownloadsController(
            _queueMock.Object,
            history,
            configurationMock.Object,
            EnrichmentTestHelper.CreateService(videoParser),
            fileNameBuilder,
            new DownloadJobFactory(fileNameBuilder, qualitySelector, Mock.Of<IEmbeddedMetadataReader>(), Mock.Of<IDownloadQueueManager>()),
            Mock.Of<ILogger<DownloadsController>>());
    }

    public static TheoryData<string> Scenarios()
    {
        var scenarios = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "GoldenData"), "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal);
        return new TheoryData<string>(scenarios);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task ProcessingChain_ShouldMatchGoldenFile(string name)
    {
        // Arrange
        var dataDirectory = Path.Combine(AppContext.BaseDirectory, "GoldenData");
        var scenario = JsonSerializer.Deserialize<Scenario>(await File.ReadAllTextAsync(Path.Combine(dataDirectory, name + ".json")), _jsonOptions)!;
        _apiHandler.SetEntries(scenario.Entries);

        // Act
        var actual = await RunAsync(scenario);

        // Assert
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(Path.Combine(GetSourceDirectory(), "GoldenData", name + ".expected.txt"), actual);
            return;
        }

        var expectedPath = Path.Combine(dataDirectory, name + ".expected.txt");
        Assert.True(File.Exists(expectedPath), $"No expected result for '{name}'. Run the tests once with {UpdateVariable}=1.");
        var expected = await File.ReadAllTextAsync(expectedPath);
        Assert.Equal(expected, actual, ignoreLineEndingDifferences: true);
    }

    private static string GetSourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private async Task<string> RunAsync(Scenario scenario)
    {
        var output = new StringBuilder();
        AppendLine(output, $"# {scenario.Description}");

        foreach (var (label, subscription) in scenario.Subscriptions)
        {
            AppendLine(output, $"\n== Subscription '{subscription.Name}': {label}");
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, downloadSubtitles: true, CancellationToken.None);
            foreach (var entry in scenario.Entries)
            {
                AppendEntry(output, entry, jobs.SingleOrDefault(j => j.ItemId == (string?)entry["id"]), "skipped");
            }
        }

        var items = (await _apiClient.SearchAsync(new ApiQueryDto { Size = scenario.Entries.Count }, CancellationToken.None)).Groups.SelectMany(g => g.Versions).ToList();

        AppendLine(output, "\n== Manual download");
        foreach (var entry in scenario.Entries)
        {
            var item = items.Single(i => i.Id == (string?)entry["id"]);
            await AppendControllerResultAsync(output, entry, () => _controller.Download(item, CancellationToken.None));
        }

        AppendLine(output, "\n== Advanced download");
        foreach (var entry in scenario.Entries)
        {
            var options = new AdvancedDownloadOptions
            {
                Item = items.Single(i => i.Id == (string?)entry["id"]),
                DownloadPath = "/manuell/serien/Eigener Ordner",
                FileName = "Eigener Name.mkv",
                DownloadSubtitles = true,
            };
            await AppendControllerResultAsync(output, entry, () => _controller.AdvancedDownload(options, CancellationToken.None), filesOnly: true);
        }

        return output.ToString();
    }

    private async Task AppendControllerResultAsync(StringBuilder output, JsonObject entry, Func<Task<IActionResult>> download, bool filesOnly = false)
    {
        _queuedJob = null;
        var result = await download();
        var error = (result as ObjectResult)?.Value as ApiErrorDto;
        AppendEntry(output, entry, _queuedJob, $"rejected: {error?.Id}", filesOnly);
    }

    private static void AppendEntry(StringBuilder output, JsonObject entry, DownloadJob? job, string reasonWithoutJob, bool filesOnly = false)
    {
        AppendLine(output, $"\n[{entry["channel"]}] {entry["title"]}");
        if (job is null)
        {
            AppendLine(output, $"  {reasonWithoutJob}");
            return;
        }

        if (!filesOnly)
        {
            AppendInfo(output, job);
        }

        foreach (var item in job.DownloadItems)
        {
            AppendLine(output, $"  {item.JobType}: {NormalizePath(item.DestinationPath)}");
            AppendLine(output, $"    from {DescribeSource(entry, item.SourceUrl)}");
        }

        if (job.NfoMetadata is { } nfo)
        {
            AppendLine(output, $"  nfo:      {NormalizePath(nfo.FilePath)}");
            AppendLine(output, $"    {DescribeFields(entry, nfo, nameof(nfo.FilePath))}");
        }

        AppendLine(output, $"  metadata: {(job.MediaMetadata is { } metadata ? DescribeFields(entry, metadata) : "-")}");
    }

    private static void AppendInfo(StringBuilder output, DownloadJob job)
    {
        var info = job.ItemInfo;
        var flags = new (string Name, bool IsSet)[]
        {
            ("show", info.IsShow),
            ("trailer", info.IsTrailer),
            ("interview", info.IsInterview),
            ("audio description", info.HasAudiodescription),
            ("sign language", info.HasSignLanguage),
            ("clear language", info.HasClearLanguage),
        };
        AppendLine(output, $"  title:    {info.Title}");
        AppendLine(output, $"  number:   season {Text(info.SeasonNumber)}, episode {Text(info.EpisodeNumber)}, absolute {Text(info.AbsoluteEpisodeNumber)}");
        AppendLine(output, $"  language: {info.Language}");
        AppendLine(output, $"  flags:    {string.Join(", ", flags.Where(f => f.IsSet).Select(f => f.Name).DefaultIfEmpty("-"))}");
        if (job.Title != info.Title)
        {
            AppendLine(output, $"  job:      {job.Title}");
        }
    }

    // Lists every field of an object, also those added later. A value taken over from the entry is shown
    // as the name of its field, e.g. "originalTitle=<title>".
    private static string DescribeFields(JsonObject entry, object value, params string[] except)
    {
        var fields = JsonSerializer.SerializeToNode(value, _jsonOptions)!.AsObject();
        return string.Join(", ", fields.Where(f => !except.Contains(f.Key)).Select(f => $"{f.Key}={DescribeValue(entry, f.Key, f.Value)}"));
    }

    private static string DescribeValue(JsonObject entry, string name, JsonNode? value)
    {
        if (value is JsonArray array)
        {
            return $"[{string.Join(", ", array.Select(v => DescribeValue(entry, name, v)))}]";
        }

        if (value is null)
        {
            return "-";
        }

        var text = value.ToString();
        if (text.StartsWith("http", StringComparison.Ordinal))
        {
            var source = DescribeSource(entry, text);
            return source == text ? text : $"<{source}>";
        }

        // A run time is a TimeSpan, the entry has seconds.
        var comparable = TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var time) && text.Contains(':', StringComparison.Ordinal)
            ? time.TotalSeconds.ToString(CultureInfo.InvariantCulture)
            : text;

        // Title and topic can be the same, so prefer the field that goes by the same name.
        var field = entry
            .Where(p => comparable.Length > 0 && p.Value?.ToString() == comparable)
            .Select(p => p.Key)
            .OrderByDescending(key => name.Contains(key, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        return field is null ? $"'{text}'" : $"<{field}>";
    }

    // Names the field of the entry a URL was taken from; derived URLs are shown in full.
    private static string DescribeSource(JsonObject entry, string url)
    {
        static string WithoutScheme(string? value) => value is null ? string.Empty : value[(value.IndexOf("://", StringComparison.Ordinal) + 1)..];

        return entry
            .Where(p => p.Key.StartsWith("url_", StringComparison.Ordinal) && WithoutScheme((string?)p.Value) == WithoutScheme(url))
            .Select(p => (string?)p.Value == url ? p.Key : p.Key + " (https)")
            .FirstOrDefault(url);
    }

    private static string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    private static void AppendLine(StringBuilder output, string line) => output.Append(line).Append('\n');

    private sealed record Scenario(string Description, IReadOnlyList<ScenarioSubscription> Subscriptions, IReadOnlyList<JsonObject> Entries);

    private sealed record ScenarioSubscription(string Label, Subscription Subscription);

    private sealed class FakeApiHandler : HttpMessageHandler
    {
        private string _response = string.Empty;

        public void SetEntries(IReadOnlyList<JsonObject> entries)
        {
            _response = new JsonObject
            {
                ["err"] = null,
                ["result"] = new JsonObject
                {
                    ["results"] = new JsonArray(entries.Select(e => e.DeepClone()).ToArray()),
                    ["queryInfo"] = new JsonObject
                    {
                        ["filmlisteTimestamp"] = 0,
                        ["searchEngineTime"] = "1",
                        ["resultCount"] = entries.Count,
                        ["totalResults"] = entries.Count,
                        ["totalRelation"] = "eq",
                        ["totalEntries"] = entries.Count,
                    },
                },
            }.ToJsonString();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_response) });
        }
    }
}
