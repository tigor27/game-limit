<#
.SYNOPSIS
  Uninstalls the GameTimeLimiter Windows Service.

.PARAMETER RemoveData
  Also deletes the service's data folder (C:\ProgramData\GameTimeLimiter),
  including usage.json, detection-cache.json and service.log. Omit this to
  keep that history/log data around after uninstalling.

.USAGE
  Right-click uninstall.ps1 -> Run with PowerShell, or from an elevated
  PowerShell prompt:
    .\uninstall.ps1
    .\uninstall.ps1 -RemoveData
#>

param(
    [switch]$RemoveData
)

$ErrorActionPreference = "Stop"

# ---- Re-launch elevated if not already running as Administrator ----
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Re-launching with administrator privileges..." -ForegroundColor Yellow
    $scriptPath = $MyInvocation.MyCommand.Path
    $argList = @("-NoExit", "-ExecutionPolicy", "Bypass", "-File", "`"$scriptPath`"")
    if ($RemoveData) { $argList += "-RemoveData" }
    Start-Process powershell.exe -ArgumentList $argList -Verb RunAs
    exit
}

$ServiceName = "GameTimeLimiterSvc"
$InstallDir  = "C:\Program Files\GameTimeLimiter"
$DataDir     = "C:\ProgramData\GameTimeLimiter"

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "==> Stopping service..." -ForegroundColor Cyan
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force
        Start-Sleep -Seconds 2
    }
    Write-Host "==> Removing service..." -ForegroundColor Cyan
    sc.exe delete $ServiceName | Out-Null
} else {
    Write-Host "Service '$ServiceName' is not installed - nothing to stop." -ForegroundColor Yellow
}

if (Test-Path $InstallDir) {
    Write-Host "==> Removing installed files at $InstallDir ..." -ForegroundColor Cyan
    Remove-Item -Recurse -Force $InstallDir
}

if ($RemoveData) {
    if (Test-Path $DataDir) {
        Write-Host "==> Removing data folder at $DataDir (usage history, logs, detection cache)..." -ForegroundColor Cyan
        Remove-Item -Recurse -Force $DataDir
    }
} else {
    Write-Host "Keeping $DataDir (usage history/logs). Re-run with -RemoveData to delete it too." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "==> Uninstall complete." -ForegroundColor Green
