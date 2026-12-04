# Claude Token Tracker — Backend

ASP.NET Core (.NET 10) API. Watches Claude Code transcript folders (`*.jsonl`) and stores every assistant
message's token usage in SQL Server (`localhost`, database `ClaudeTokenTracker`). Your history stays even after
you delete a session or Claude Code cleans up old transcripts.

API only: the website is the separate `ClaudeTokenTracker-Frontend` project.

- `ClaudeTokenTracker.Api`: a FileSystemWatcher per watch folder, EF Core, a minimal API (`/api/...`) and SignalR (`/hubs/usage`).
- `sql/grant-service-login.sql`: gives `NT AUTHORITY\SYSTEM` access to the database for the Windows Service.

## Run (development)
```powershell
cd ClaudeTokenTracker.Api; dotnet run --no-launch-profile     # API + watcher on http://localhost:5180
```

## Install as a Windows Service (starts with Windows)
Stop any `dotnet run` instance first (it uses the same port), then in an **Administrator** PowerShell:
```powershell
.\install-service.ps1
```
Publishes to `C:\Services\ClaudeTokenTracker`, grants the service account database access and installs/starts the
service. Run it again to update.

## Configuration (`appsettings.json`)
- `Urls`: where the API listens (`http://localhost:5180`).
- `Cors:AllowedOrigins`: every origin the UI is served from. Must not be empty (SignalR sends credentials, so no
  wildcard). Defaults: `http://localhost:4300` (`ng serve`) and `http://localhost:5181` (the IIS site).
- `Tracker:DefaultPaths`: default watch folder, only used while the folder list is empty.
- `Tracker:RescanMinutes` (5): full rescan interval, as a safety net on top of the watcher.

## Notes
- It reads only the new bytes of each file, and saves each API response once (keyed on `message.id:requestId`).
- Schema changes: `dotnet ef migrations add <Name> -o Data/Migrations`; they're applied automatically at startup.
- One-off import from the old SQLite store: `dotnet run -- --import-sqlite <path to usage.db>`.
