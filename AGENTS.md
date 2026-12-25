# AGENTS.md — Jellyfin.Plugin.MediathekViewDL

Jellyfin plugin (C# / .NET 9, Vue.js 3 frontend) that searches and downloads German public broadcasting content via MediathekViewWeb API.

## Upstream / Original Repo

The original/canonical upstream is **`CatNoir2006/jellyfin-plugin-MediathekViewDL`**.

- The local `origin` remote in this checkout may point at a personal fork (e.g. `CatNoirBot/...`) and is **not** the source of truth.
- The plugin manifest (`build.yaml` → `owner: "CatNoir2006"`) and the Jellyfin plugin manifest repository (`CatNoir2006/jellyfin-plugin-manifest`) are owned by `CatNoir2006`.
- **When searching GitHub for issues, PRs, releases, or historical context, always scope queries to `CatNoir2006/jellyfin-plugin-MediathekViewDL`** (e.g. via `repo:CatNoir2006/jellyfin-plugin-MediathekViewDL` in `search_issues`, `search_pull_requests`, `search_code`, `list_issues`, etc.).

## Tooling Notes

- **Use the built-in tools** (`read`, `glob`, `grep`, `edit`, `write`, `bash`) instead of shell equivalents like `cat`, `head`, `tail`, `sed`, `awk`, or `echo` for file operations. Only fall back to `bash` for those commands when truly necessary.
- Prefer `grep` over `rg`/`grep` via `bash`; prefer `glob` over `find`; prefer `read` over `cat`/`head`/`tail`.

## Build & Test

```bash
dotnet build Jellyfin.Plugin.MediathekViewDL.sln   # also builds Vue.js via MSBuild target
dotnet test Jellyfin.Plugin.MediathekViewDL.sln
```

Vue.js frontend can be built standalone:
```bash
cd Jellyfin.Plugin.MediathekViewDL/Configuration/Web/VueJS && npm install && npm run build
```

**Prerequisites:** .NET 9 SDK (pinned in `global.json`), Node.js (for Vue build). `TreatWarningsAsErrors=true` — build warnings are failures.

## Database Migrations

Requires `EnableEfDesign` env var (excludes EF Core design-time tools from production builds):
```bash
EnableEfDesign=true dotnet tool run dotnet-ef migrations add <Name> --project Jellyfin.Plugin.MediathekViewDL
```
The variable alone is not enough: with the project file as it is, the command stops with "doesn't reference Microsoft.EntityFrameworkCore.Design". Change two lines in `Jellyfin.Plugin.MediathekViewDL.csproj` for the command and **undo them afterwards, never commit them** (the EF Core packages must stay excluded, otherwise there are problems in Jellyfin at runtime):
- `Microsoft.EntityFrameworkCore.Design`: add `runtime;` to `IncludeAssets`
- `Microsoft.EntityFrameworkCore.Sqlite`: remove `<ExcludeAssets>runtime</ExcludeAssets>`

`dotnet-ef` is a local tool (`.config/dotnet-tools.json`). Existing migrations are in `Data/Migrations/`.

## Architecture

- **Separate API project:** `MediathekView.Api/` (namespace `MediathekView.Api.*`) is a standalone C# class library containing the MediathekViewWeb/Zapp API client (`Api/External`, DTOs, `QueryParser`, `Exceptions`), with **no Jellyfin or plugin-configuration dependency**. The plugin references it via `ProjectReference` (issue #201).
- **Search results are groups (issue #241):** `SearchAsync` and `GetEntryByIdAsync` return `ResultGroupDto` = one episode or film with its versions (`ResultItemDto`, one MediathekView entry each). MediathekViewWeb does not group yet, so `DtoConverter` makes one group with one version per entry and leaves the optional fields (`GroupId`, season, episode, type, tags; per version language and flags) empty. `null` means "MediathekView does not say so", never fill them with guesses. Groups are only merged, never split up. `SearchController` still returns the flat list of versions the UI expects. Criteria the API does not know (excluded terms, date range) are applied in `External/LocalSearchFilter.cs` only. They make a page shorter: for the search page the client goes on with the next pages until the page is full (`ApiQueryDto.FillPage`), a subscription run goes through the pages itself and switches that off. MediathekViewWeb sends at most 1000 entries at once and answers HTTP 500 beyond the 10,000th (`ApiQueryDto.MaxSize`/`MaxResults`).
- **Enrichment (issue #241):** `Services/Enrichment/` collects what is known about an entry, independent of any subscription. Every `IEnricher` is one source and returns only what it knows; `EnrichmentService` asks them from the lowest `FactSource` to the highest (`Title` < `Url` < `ExternalApi` < `MediathekView`) and merges the results. The higher source wins, other values stay in `Fact<T>.Deviations` for diagnosis. No fact means "nobody said anything", a fact with the value `null` means "there is none". `EpisodeFacts` belong to the group, `VersionFacts` to one version. A new source = a new `IEnricher` registered in `ServiceRegistrator.cs`; a failing source is logged and skipped. `ArtePlaylistEnricher` is the only one that needs the network: the address of some arte entries does not name the language, but the playlist behind it does (half of them are not German). Without an answer the language is "und" and `VersionFacts.CanBeAskedAgain` tells whether waiting helps: a download waits with the whole programme for the next run, at most a day. It must never count as German, and a guess would stay in the history for good. Subscription settings must not be read here. `EnrichedGroup.ToVideoInfo` is the bridge to the stages that still work with the mutable `VideoInfo`. `IVideoParser` itself only knows text; `LocalMediaScanner` (file names) and `MediathekMetadataResolver` still call it directly.
- **Asking arte (issue #241):** `Services/Arte/ArteVersionFinder` replaces the entries of an arte programme with the versions arte's own player interface names, before the enrichment and only if the subscription wants it (`SearchArteLanguages`; `null` = off for a subscription, on as a default). One request per page (`de`, `fr`), cached for a day (an old answer still counts if arte cannot be reached), at most 250 programmes per subscription run, those without an answer first. **No answer is not the same as no versions:** without an answer it can read (no connection, any error but 404 and 410, no JSON) the entries are left out and wait for the next run, because the entries of MediathekView have other titles and languages and would come once more later. After a day without an answer they are taken anyway, so nothing waits forever. The virtual channel and the subscription test always show them. The same goes for a video whose subtitles cannot be read. `ResultItemDto.Replaces` keeps the entries of MediathekView, so that the history still recognizes what was downloaded from them; `DownloadJob.ReplacedItems` puts those with the same soundtrack into the history as well (without a path), so that nothing comes twice after the option is switched off or the ID of an entry changes. A real run adds those that are listed later (`RememberReplacedAsync`). Subtitles are read from the playlist of the page and only for versions that are downloaded. If the main video has no fitting resolution, `SubscriptionProcessor` takes the picture from the next version. The interface is not documented and can change at any time.
- **Merging groups (issue #241):** `Services/Grouping/GroupMerger` merges the groups of one subscription run that are the same episode, right after the enrichment. An `IGroupingRule` returns a key per group, equal keys belong together, and rules can chain. `MediathekViewGroupingRule` uses the group ID of MediathekView, which is still empty. `ArteGroupingRule` uses the number of the programme in arte's page address, which all languages share; there the German page names the episode, because titles and numbers of the other languages mean something else (`EpisodeFacts.CompleteWith`). A new rule = a new `IGroupingRule` registered in `ServiceRegistrator.cs`. `EnrichedGroup.Key` names the group and says who chose the key. Groups are never split up, with one exception: only entries with the same `VideoRole` (programme, trailer or interview, and the part of an episode shown in halves) are versions of each other; `EnrichmentService` and `GroupMerger` keep the others apart even if MediathekView or a rule puts them together, otherwise a trailer would turn the whole episode into a trailer. A rule whose key a trailer never shares says so with `SharesKeyWithExtras` (arte: the trailer has a number of its own, and only the German title tells the role).
- **Planning (issue #241):** `Services/Planning/DownloadPlanner` is the only place that applies the settings of a subscription to a video: whether it is wanted (`SkippedVersion` with a `SkipReason` otherwise), what it is (`PlanKind`), title, number, language, file type and folder. The result is the immutable `DownloadPlan`. `FileNameBuilderService`, NFO, embedded metadata and the virtual channel read only the plan and must not look at `Subscription` again; a new subscription rule belongs into the planner. The planner is pure: no I/O, no database. The video always comes from the main version (German, without audio description or plain language), other versions only add their sound track. Exceptions for arte only: without a planned German version the best other one is saved as a video (`VersionPreference`), and so is a version with another length, whose sound would not fit the picture. Jellyfin only finds a soundtrack or subtitle whose name begins with that of the video, up to a dot. So all versions of an arte programme share title and date (`EnrichedGroup.GetNamingEntry`), and the video they go by has no language in its name, whatever it is (`DownloadPlan.IsMainVideo`). **A file without a language in its name is not German:** `MediaMetadataExtensions.HasLanguageOf` compares what the plugin noted in the file (JSON, or arte's code in the address for older files). Never use the language tag of the track for that, broadcasters call some German sound "eng"; the plugin therefore writes the right tag itself. If the video is there in another language, `DownloadJobFactory` only adds the soundtrack, German as "Titel.deu.default.mka" (Jellyfin reads the default flag of an external soundtrack only from its name), or the whole video "Titel.deu.mkv" if the length differs. Manual downloads use `PlanManualDownload`.
- **Duplicates (issue #241):** `Services/Duplicates/DuplicateFinder` checks the planned versions against history and library and returns a `DuplicateCheck`: what is `Missing` and what is `Existing`, with a reason. If it has both, the episode is known and only gets another version. Versions of a group with the same soundtrack are taken once (`ExistenceReason.SameSoundtrack`), the others stay as `PlannedVersion.Alternatives` in case the first one has no fitting video. It only looks and must never write. `SubscriptionProcessor.ProcessSubscriptionAsync`, a real run, is the only one that adds files found in the library to the history; the virtual channel, the subscription test and `GetJobsForSubscriptionAsync` change nothing.
- **Subscription runs (issue #241):** `Services/Subscriptions/Runs/SubscriptionRunner` is the only place that runs a subscription, for the scheduled task and for the API, one after another and each subscription only once at a time. A `SubscriptionRun` has the status, the progress and a `RunLogEntry` for every entry with the decision (`RunOutcome`) and the reason. Whoever leaves an entry out or cannot download it has to call `run.Note`, otherwise the user cannot find out why something is missing (`run.AddEpisode` says which entries belong together, and the numbers are those of the episodes: the most important decision about any of its versions counts); the German texts are in `RunTexts`, the server's log stays English. The runs are only in memory, the full log only of the last run of each subscription. `RunsTab.vue` shows them, `RunLog.vue` is also used for the test of a subscription (`Subscriptions/Test/Run`), and `RunFormat.js` has the words for both. All jobs of an episode are queued together as soon as they are known, not at the end of the run: planning a soundtrack while its video is already in the queue would let it wait. Downloads can finish while the run goes on, so it holds back the library scan (`IDownloadQueueManager.HoldLibraryScan`).
- **Jobs (issue #241):** `Services/Jobs/DownloadJobFactory` is the only place that creates a `DownloadJob`, for subscriptions, manual and advanced downloads. It takes a `PlannedVersion` and `JobSettings` and picks the video address, all files, NFO and embedded metadata. `JobSettings.ForSubscription` / `ForManualDownload` hold the differences; the advanced dialog only adds `CustomPaths`. Without a job it returns a `JobFailure`. The plan only knows what is listed now, but the main video of an arte programme can be in any language, whichever came first. `PlaceAsync` adapts a version to the video that is there: only its sound if the length and the programme match, otherwise the whole video with its language in the name. The language comes from the embedded metadata (`HasLanguageOf`), never from the file name or the broadcaster's tags; without a note a file counts as German. If a file cannot be read (`EmbeddedMetadata.IsUnreadable`), nothing is decided: the versions wait for the next run and must not get into the history. **A file with the name of a job is not always its video:** many episodes only have the title of their series. `Programme.IsOther` compares the number of the programme at arte. Other broadcasters have none: there, another page of the same broadcaster counts as another programme if the length differs, or if both are only called like their topic and were broadcast on different days; otherwise it is listed twice. `SameTitleResolver` adds the date (and the number or the time, if that is not enough) to the title before the versions are placed, and `DownloadManager` refuses a file of another programme. Otherwise the job would succeed without a download and the programme would count as downloaded for ever.
- **Client options coupling:** `MediathekViewApiClient` takes `IOptionsMonitor<MediathekViewApiClientOptions>` (MaxSearchPages/AllowHttp/FetchStreamSizes). The plugin supplies a live view of the plugin configuration through `Configuration/MediathekViewApiClientOptionsMonitor.cs`, registered in `ServiceRegistrator.cs`.
- **Plugin entry:** `Plugin.cs` (BasePlugin<PluginConfiguration>)
- **DI:** `ServiceRegistrator.cs` (IPluginServiceRegistrator)
- **Scheduled download task:** `Tasks/DownloadScheduledTask.cs`
- **Metadata providers (issue #208):** `Providers/` — `IRemoteMetadataProvider` for Episode/Movie/Series, `IExternalId`, `IExternalUrlProvider` (discovered by Jellyfin, no DI registration). The lookup logic lives in `MediathekMetadataResolver` (registered in `ServiceRegistrator.cs`): ID from download history / provider IDs → `/api/entries`, then embedded metadata (`Services/Metadata/EmbeddedMetadataReader.cs`), then a fuzzy search.
- **Subtitle provider (issue #137):** `Providers/MediathekSubtitleProvider.cs` (`ISubtitleProvider`). Lookup: history ID → `GetEntryByIdAsync`, embedded subtitle URL, embedded ID → `GetEntryByIdAsync` (exact matches), then `IMediathekMetadataResolver.SearchItemsAsync` (partial matches, uses `MediathekItemMetadata.SubtitleUrls`). `SearchPartialMatchesAsync` searches with each topic and then by title only (`IsEpisode = false`, numbers kept); it runs first with the embedded `OriginalTitle`/`OriginalTopic`, then with the Jellyfin name and, for episodes, the series' `MediathekViewTopic` provider id via `ILibraryManager.FindByPath`, `SeriesName` and the series folder name (`SubtitleSearchRequest` has no series provider ids). Jellyfin's `LibraryOptions.RequirePerfectSubtitleMatch` defaults to `true`, so the scheduled subtitle task skips partial matches by default. Jellyfin resolves `ISubtitleProvider` via DI (`IEnumerable<ISubtitleProvider>` in `SubtitleManager`), so it **must** be registered in `ServiceRegistrator.cs`. Only WebVTT: `SubtitleManager` only saves formats from `NamingOptions.SubtitleFileExtensions` (no `ttml`).
- **Config:** `Configuration/PluginConfiguration.cs` — uses grouped settings classes (`SearchSettings`, `DownloadSettings`, etc.)
- **Database (issue #241):** EF Core SQLite via `MediathekViewDlDbContext`, always through `IDbContextFactory`. The download history has three levels: `HistoryEpisode` (episode or film of one subscription) → `HistoryVersion` (one entry of MediathekView or one version of arte) → `HistoryFile`. `null` means "not known", never store an empty string or `Guid.Empty`. `DbDownloadHistoryRepository.AddAsync` finds the episode a new version belongs to: by the key all versions share (`GroupKey`, only stored if MediathekView or arte gave it; arte's decides alone, because only the German page calls an interview one), by an entry they have in common, or because title, series and numbers are the same (without a season also the time of the broadcast, all versions are listed with the same one). A file with the origin `Replaced` has no path: the address must not be downloaded any more, because another entry with the same soundtrack or another address of the same file was taken. What is added is built in `Services/History/HistoryEpisodeFactory`. If the video of an arte programme was saved under another title (only the French page was listed then), `KnownVideoFinder` finds it by the key, and all further versions go by its name (`DownloadPlan.KnownVideoPath`). A video that neither names its language nor has a note does not count, it could be in any language. Load episodes with `AsSplitQuery`, otherwise SQLite goes through the whole history. Times are stored in UTC without an offset, SQLite cannot sort `DateTimeOffset`. Before the structure changes, `DatabaseMigrator` copies the database to `mediathek-dl.db.<last migration>.bak`.
- **Vue.js UI:** `Configuration/Web/VueJS/` — compiled output is an embedded resource (gitignored), built as Vite library with CSS injected inline
- **Setup tour:** `components/GuidedTour.vue` + `utils/TourSteps.js` walk through the real page instead of a separate form. Steps reference elements via `data-tour="…"` (and settings sections via `data-tour-section="…"`), so keep those attributes when restructuring the UI. `PluginConfig.vue` passes the tour its actions (`tourContext`) and reports user actions with `tourRef.notify(...)`. The tour sits at z-index 10002: above the subscription editor (9999), below the test results modal (10010) and Jellyfin's dialogs. Completion is still stored as `WizardCompleted`.

## Code Style

- `_camelCase` for all fields (underscore prefix), `PascalCase` for everything else
- Allman braces, 4-space indent (2 for YAML/XML)
- StyleCop enforced via `jellyfin.ruleset` — key suppressions: no `this.` prefix, usings outside namespace allowed, no file headers required
- Key analyzer rules enforced as errors: CA1305 (IFormatProvider), CA1725 (parameter names), CA2016 (CancellationToken), CA2254 (static log templates)

## Jellyfin Plugin Conventions

- Never `new HttpClient()` — use `IHttpClientFactory`
- Never hardcode paths — use `IApplicationPaths`
- `System.Text.Json` only (no Newtonsoft)
- `record` types for DTOs
- XML summary comments on public members
- Jellyfin Controller/Model/EF Core packages are excluded from plugin bundle (provided by server at runtime)
- `FuzzySharp.dll` gets special MSBuild handling — `netstandard2.1` version copied to output, native runtime folders cleaned to prevent `BadImageFormatException`

## Tests

- xUnit + Moq, flat layout in `Jellyfin.Plugin.MediathekViewDL.Tests/`
- Test naming: `MethodName_ShouldExpectedBehavior` or `MethodName_ExpectedBehavior_WhenCondition`
- Every test uses explicit `// Arrange`, `// Act`, `// Assert` comment blocks
- Constructor-based setup with mocks, no shared fixtures
- When changing or adding production code, keep existing tests up to date and add new tests for new logic
- **Golden tests (issue #241):** `GoldenTests.cs` runs real MediathekView entries (`GoldenData/<Scenario>.json`: raw API entries plus subscriptions) through the whole chain, from the API response to the finished `DownloadJob`, and compares the result with `GoldenData/<Scenario>.expected.txt`. The expected files describe the current behaviour, including known quirks. A refactoring must not change them. After an intended change, run the tests once with `UPDATE_GOLDEN=1` and review the diff; never regenerate them just to make a test pass. A new scenario only needs a new `.json` file.

## Verification

After any change: `dotnet build` and `dotnet test` must both pass. For UI changes, verify `npm run build` in the VueJS directory succeeds. The CI delegates to `jellyfin/jellyfin-meta-plugins` reusable workflows.

Update `README.md` for user-facing changes.

## Notes

When working on this codebase, note interesting Jellyfin-specific patterns or APIs for future development:

- `ApiClient.getUrl()` prepends base URL — use for all Jellyfin system endpoints
- `ApiClient.getJSON(url)` for JSON responses, `ApiClient.ajax({ type, url, dataType })` + `.text()` for plain text
- `window.isSecureContext` check + `prompt()` fallback for clipboard API (non-HTTPS dev environments)
- `Dashboard.alert()` for toast notifications, `Dashboard.confirm()` for confirmation dialogs
- Log files API: `GET System/Logs` (returns `LogFile[]`), `GET System/Logs/Log?name=` (returns plain text, requires admin)
- Jellyfin log entry format: `[YYYY-MM-DD HH:MM:SS.mmm +ZZZZ] [LEVEL] [THREAD_ID] Namespace.Class: Message`
- Multi-line log entries (stack traces) continue until the next timestamp line
