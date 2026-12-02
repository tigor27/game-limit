<#
.SYNOPSIS
  Installs GameTimeLimiter as a Windows Service. Run this after unzipping -
  it expects GameTimeLimiter.exe and games.json to sit in the same folder
  as this script.

.USAGE
  Right-click install.ps1 -> Run with PowerShell (it will prompt for
  administrator elevation automatically), or from an elevated PowerShell
  prompt:
    .\install.ps1
#>

$ErrorActionPreference = "Stop"

# ---- Re-launch elevated if not already running as Administrator ----
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Re-launching with administrator privileges..." -ForegroundColor Yellow
    $scriptPath = $MyInvocation.MyCommand.Path
    Start-Process powershell.exe -ArgumentList "-NoExit", "-ExecutionPolicy", "Bypass", "-File", "`"$scriptPath`"" -Verb RunAs
    exit
}

$ServiceName = "GameTimeLimiterSvc"
$DisplayName = "Game Time Limiter"
$InstallDir  = "C:\Program Files\GameTimeLimiter"

$scriptDir  = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceExe  = Join-Path $scriptDir "GameTimeLimiter.exe"
$sourceJson = Join-Path $scriptDir "games.json"

if (-not (Test-Path $sourceExe)) {
    throw "GameTimeLimiter.exe not found next to install.ps1 at $scriptDir - make sure you extracted the full zip contents before running this."
}

Write-Host "==> Installing to $InstallDir ..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

# If the service already exists (reinstall/upgrade), stop and remove it
# first so we can safely replace the binary and re-register cleanly.
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "==> Existing installation found - stopping and removing old service..." -ForegroundColor Cyan
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force
        Start-Sleep -Seconds 2
    }
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 1
}

Write-Host "==> Copying files..." -ForegroundColor Cyan
Copy-Item $sourceExe (Join-Path $InstallDir "GameTimeLimiter.exe") -Force

# Preserve an existing games.json (the user's customized tracked/excluded
# lists and limits) rather than overwriting it on a reinstall/upgrade.
$destJson = Join-Path $InstallDir "games.json"
if (Test-Path $destJson) {
    Write-Host "    games.json already exists at destination - leaving your existing settings in place." -ForegroundColor Yellow
} else {
    Copy-Item $sourceJson $destJson -Force
}

Write-Host "==> Registering service..." -ForegroundColor Cyan
New-Service -Name $ServiceName `
    -BinaryPathName "$InstallDir\GameTimeLimiter.exe" `
    -DisplayName $DisplayName `
    -Description "Monitors and limits daily game playtime." `
    -StartupType Automatic | Out-Null

Write-Host "==> Starting service..." -ForegroundColor Cyan
Start-Service -Name $ServiceName

$status = (Get-Service -Name $ServiceName).Status
Write-Host ""
Write-Host "==> Done. Service status: $status" -ForegroundColor Green
Write-Host "    Installed to: $InstallDir"
Write-Host "    Logs at:      C:\ProgramData\GameTimeLimiter\service.log"
Write-Host "    Edit $InstallDir\games.json to customize tracked games and limits."
