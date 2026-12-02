<#
.SYNOPSIS
  Publishes GameTimeLimiter as a self-contained single-file exe and bundles
  it with games.json, install.ps1 and uninstall.ps1 into a distributable
  GameTimeLimiter-Setup.zip.

.USAGE
  Run from PowerShell, from this same folder:
    .\make-package.ps1
#>

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "==> Publishing self-contained service build..." -ForegroundColor Cyan
dotnet publish $scriptDir -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true

$publishDir = Join-Path $scriptDir "bin\Release\net8.0-windows\win-x64\publish"
$exePath = Join-Path $publishDir "GameTimeLimiter.exe"
if (-not (Test-Path $exePath)) {
    throw "Publish output not found at $exePath - check the dotnet publish step above for errors."
}

$stageDir = Join-Path $scriptDir "dist\GameTimeLimiter-Setup"
if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

Write-Host "==> Staging package contents..." -ForegroundColor Cyan
Copy-Item $exePath (Join-Path $stageDir "GameTimeLimiter.exe")
Copy-Item (Join-Path $publishDir "games.json") (Join-Path $stageDir "games.json")
Copy-Item (Join-Path $scriptDir "install.ps1") (Join-Path $stageDir "install.ps1")
Copy-Item (Join-Path $scriptDir "uninstall.ps1") (Join-Path $stageDir "uninstall.ps1")

$zipPath = Join-Path $scriptDir "GameTimeLimiter-Setup.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath }

Write-Host "==> Creating zip package..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "==> Done: $zipPath" -ForegroundColor Green
Write-Host "    Send this zip to whoever needs it. They should extract it"
Write-Host "    fully, then right-click install.ps1 -> Run with PowerShell"
Write-Host "    (it will prompt for administrator elevation automatically)."
