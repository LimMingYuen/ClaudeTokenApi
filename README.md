# Claude Token Tracker — Backend

ASP.NET Core (.NET 10) API. Watches Claude Code transcript folders (`*.jsonl`) and stores every assistant
message's token usage in SQL Server (`localhost`, database `ClaudeTokenTracker`). Your history stays even after
you delete a session or Claude Code cleans up old transcripts.

API only: the website is the separate `ClaudeTokenTracker-Frontend` project.

- `ClaudeTokenTracker.Api`: a FileSystemWatcher per watch folder, EF Core, a minimal API (`/api/...`) and SignalR (`/hubs/usage`).
- `sql/grant-service-login.sql`: gives `NT AUTHORITY\SYSTEM` access to the database for the Windows Service.

## Run (development)
```powershell
cd ClaudeTokenTracker.Api; dotnet run --no-launch-profile --environment Development   # API + watcher on http://localhost:5180
```
Without `--environment Development` the app runs as Production and loads `appsettings.Production.json`, so it would
take the service's port. The OpenAPI document (`/openapi/v1.json`) and the Scalar API reference (`/scalar`) are mapped
only in the Development environment; `dotnet run` with the `http` launch profile also opens `/scalar` in the browser.

## Test
```powershell
dotnet test ClaudeTokenTracker.Api.Tests/ClaudeTokenTracker.Api.Tests.csproj
```
`CommentTests` checks every C# comment against the Comments section of the workspace `CLAUDE.md`.
The tests under `Services/` cover transcript parsing, ingestion, UTC JSON dates and watch folder paths. The ingestor
tests run against an in-memory SQLite database and temporary files, so no SQL Server is needed.
`UsageEndpointsTests` maps `MapUsageApi()` on an ASP.NET Core test server with in-memory SQLite instead of starting
`Program`, which needs SQL Server and runs its migrations. Its service and JSON setup mirrors `Program.cs`, so keep the
two in step. Query translation is checked against SQLite only, not SQL Server.
`UsageHubTests` runs the watcher as a hosted service on a temporary folder, connects a SignalR client over long
polling, writes transcripts and checks the `usageUpdated` counts the hub pushes.

## Install as a Windows Service (starts with Windows)
Stop any `dotnet run` instance first (it uses the same port), then in an **Administrator** PowerShell:
```powershell
.\install-service.ps1
```
Publishes a self-contained `win-x64` build (the .NET runtime is included, so the service does not depend on an
installed one) to `C:\Services\ClaudeTokenTracker`, grants the service account database access and installs/starts the
service. Run it again to update; runtime security patches arrive only that way.

## Configuration (`appsettings.json`)
`appsettings.Production.json` overrides it for the Windows Service (Production environment): port 8888, the IIS and
production UI origins, and a 1-minute rescan.
- `Urls`: where the API listens (`http://localhost:5180`).
- `Cors:AllowedOrigins`: every origin the UI is served from. Must not be empty (SignalR sends credentials, so no
  wildcard). Defaults: `http://localhost:4300` (`ng serve`) and `http://localhost:5181` (the IIS site).
- `Tracker:DefaultPaths`: default watch folder, only used while the folder list is empty.
- `Tracker:RescanMinutes` (5): full rescan interval, as a safety net on top of the watcher.
- `Retention:UsageDays` (0): usage rows older than this many days are rolled up into hourly totals by the daily
  sweep; 0 keeps every row.

## Notes
- It reads only the new bytes of each file, and saves each API response once (keyed on `message.id:requestId`).
  Claude Code writes one API response as several transcript lines that repeat the same usage; the key deduplicates them.
- Files are opened with full sharing because Claude Code may still be writing or deleting them. Only complete lines
  are read; a half-written last line is read on the next change. A file shorter than its stored offset was rewritten
  and is read again from the start (rows still dedupe).
- `UsageMessages` and `TrackedFiles` are clustered on a `bigint` identity `Id`, so new rows append at the end of the
  table instead of splitting pages, and every other index carries an 8-byte key. `MessageKey` and `PathHash` are unique
  indexes. `PathHash` is a SHA-256 of the lower-cased full path because SQL Server limits key size and paths can be long.
- The `LongIdsAndUniqueKeys` migration copies each table into a new one already keyed on `Id`, then renames it. Adding
  a clustered key to the existing table sorts whole rows; on a machine short of free memory that sort waited over 40 s
  for its memory grant, past EF's 30 s command timeout, which fails startup. The copy needs no sort.
- `RetentionService` runs at startup and then daily. It deletes `TrackedFiles` rows whose transcript is gone (Claude
  Code deletes transcripts after 30 days by default); if the file comes back it is read from the start and its rows
  dedupe.
- When `Retention:UsageDays` is above 0 it also rolls usage rows older than that (cut at a whole UTC hour) into
  `UsageHours`: one row per UTC hour, session, project, model and watch folder, with the row count, token sums and the
  first and last message times. The insert and the delete run in one serializable transaction.
- The summary, daily, hourly and breakdown endpoints read `UsageMessages` and `UsageHours` together (`UNION ALL`), so
  their numbers are the same before and after a roll-up. Only `/usage/recent` lists single messages and sees just the
  kept rows. Rolled-up hours are placed by their start, so a time zone with a non-whole-hour offset (India, +5:30)
  shows them up to 30 minutes off, and a `days` window that cuts through a rolled-up hour counts all of it or none.
- A message is rolled up once its key is gone, so the ingestor and the SQLite import skip lines older than the end of
  the latest rolled-up hour; otherwise a re-read transcript would count them twice. A watch folder added later with
  transcripts that old has those lines skipped too.
- Each usage row stores its list price in USD (`CostUsd`), worked out once at ingest by `PriceList` from the
  `ModelPrices` table (per million tokens, one row per model and standard or fast speed, seeded by the `AddUsageCost`
  migration from the Anthropic API list prices). 5-minute cache writes cost 1.25× input and 1-hour writes 2× input,
  using the `cache_creation` split in the transcript; a line without that split, and every row imported from SQLite,
  counts all cache writes as 1-hour (Claude Code's duration). Web searches add $0.01 each. A dated model ID such as
  `claude-haiku-4-5-20251001` takes the price of `claude-haiku-4-5`; a model with no row (`<synthetic>`, a new model)
  gets a null cost and adds nothing to the totals until a price row is added.
- Prices are fixed on each row, so a changed or added `ModelPrices` row affects new rows only. `UsageHours` keeps the sum
  of its rows' costs. The `AddUsageCost` migration priced the rows that existed before it at standard speed with all
  cache writes as 1-hour, since those rows have no duration split. `AddClaude56Prices` added Opus 5.6 and Sonnet 5.6
  and priced their unpriced `UsageMessages` rows.
- The cost is the API list price. On a Pro or Max subscription it is what the same usage would cost on the API, not
  the bill. Haiku 5.5's higher rate for prompts over 100K tokens is not applied.
- The watcher queues every `*.jsonl` change, waits 500 ms for a burst of writes to settle, then ingests. It also scans
  every folder at startup, every `Tracker:RescanMinutes`, and whenever a `FileSystemWatcher` reports an error (buffer
  overflow). Scans are cheap: unchanged files are skipped by offset.
- The project name is the folder directly under `.../projects`; subagent transcripts live deeper, in
  `projects/<project>/<session>/subagents/`.
- Removing a watch folder stops watching only; usage already stored is kept.
- The SQLite import tags every row with the watch folder given on the command line, since `usage.db` stores no file
  paths. It takes the project from `cwd` (every non-alphanumeric character becomes `-`, the same naming Claude Code uses
  for project folders), because the old tracker named subagent rows `subagents`.
- SQL Server returns `datetime2` as `Kind=Unspecified`; `UtcDateTimeConverter` writes every time with a trailing `Z`
  so the browser converts it to local time. "Today" in the summary starts at the server's local midnight; the daily
  chart groups by the browser's local day using its `tzOffsetMinutes`.
- As a Windows Service the working directory is System32, so the content root (appsettings) is set to the exe
  folder. Log files go to `Serilog:WriteTo` → `C:/ApplicationLog/ClaudeTokenTrackerLog/tracker-<date>.log`. A bootstrap console logger catches startup failures before Serilog's configured logger takes over.
- `System.Text.Json` is referenced directly at 11.0.1 only to lift the 11.0.0 that Serilog.AspNetCore pulls in through
  `Microsoft.Extensions.DependencyModel` (GHSA-jhxf-6qff-p2jg, GHSA-mr7c-36pq-2g89), which fails CI's vulnerable
  package check. Drop the reference once Serilog depends on a fixed version.
- Schema changes: `dotnet ef migrations add <Name> -o Data/Migrations`; they're applied automatically at startup.
- One-off import from the old SQLite store: `dotnet run -- --import-sqlite <path to usage.db> <watch folder>`.
