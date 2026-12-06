# Publishes the API and installs/updates the ClaudeTokenTracker Windows Service (API only, http://localhost:5180).
# The website is separate: see ..\ClaudeTokenTracker-Frontend.
# Run from an elevated (Administrator) PowerShell:  .\install-service.ps1
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$target = 'C:\inetpub\ClaudeToken\ClaudeTokenApi'
$name = 'ClaudeTokenTracker'

if (Get-Service $name -ErrorAction SilentlyContinue) {
    Write-Host 'Stopping existing service...'
    Stop-Service $name -ErrorAction SilentlyContinue
}

Write-Host "1/3 Publishing API to $target..."
dotnet publish "$root\ClaudeTokenTracker.Api" -c Release -r win-x64 --self-contained -o $target
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

Write-Host '2/3 Granting the service account access to SQL Server...'
sqlcmd -S localhost -E -b -i "$root\sql\grant-service-login.sql"
if ($LASTEXITCODE) { throw 'SQL grant failed' }

Write-Host '3/3 Installing service...'
if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
    New-Service -Name $name -BinaryPathName "`"$target\ClaudeTokenTracker.Api.exe`"" `
        -DisplayName 'Claude Code Token Tracker API' -StartupType Automatic `
        -Description 'Watches Claude Code transcripts and stores token usage in SQL Server.'
    sc.exe failure $name reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
}
Start-Service $name
Write-Host 'Done. API on http://localhost:5180 (try /api/status)'
