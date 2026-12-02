<#
.SYNOPSIS
  Publishes GameTimeLimiter as a self-contained single-file exe, then
  packages it into GameTimeLimiterSetup.msi using the WiX Toolset v4 CLI.

.PREREQS (one-time, run these first)
  dotnet tool install --global wix
  (requires .NET 8 SDK already installed, which you have since you built
  the service itself)

.NOTES
  WiX Toolset v7+ requires accepting its Open Source Maintenance Fee (OSMF)
  EULA once before it will run anything. For non-commercial/personal use
  there is no fee owed (it only applies once a project using WiX earns
  over $10,000/year), but the acceptance step itself is still required.
  This script accepts it automatically (idempotent - safe to run every
  time; WiX remembers the acceptance after the first run).
  Details: https://docs.firegiant.com/wix/osmf/

.USAGE
  Run from PowerShell, from this same folder:
    .\build-installer.ps1
#>

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "==> Accepting WiX Toolset EULA (one-time, remembered after this)..." -ForegroundColor Cyan
wix eula accept wix7

Write-Host "==> Publishing self-contained service build..." -ForegroundColor Cyan
dotnet publish $scriptDir -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true

$publishDir = Join-Path $scriptDir "bin\Release\net8.0-windows\win-x64\publish"
$exePath = Join-Path $publishDir "GameTimeLimiter.exe"

if (-not (Test-Path $exePath)) {
    throw "Publish output not found at $exePath - check the dotnet publish step above for errors."
}

Write-Host "==> Building MSI installer..." -ForegroundColor Cyan
$outputMsi = Join-Path $scriptDir "GameTimeLimiterSetup.msi"

wix build (Join-Path $scriptDir "Package.wxs") `
    -d "PublishDir=$publishDir" `
    -arch x64 `
    -o $outputMsi

if (Test-Path $outputMsi) {
    Write-Host ""
    Write-Host "==> Done: $outputMsi" -ForegroundColor Green
    Write-Host "Install with:   msiexec /i `"$outputMsi`""
    Write-Host "Silent install: msiexec /i `"$outputMsi`" /qn"
    Write-Host "Uninstall with: msiexec /x `"$outputMsi`""
} else {
    throw "MSI build appears to have failed - check the wix build output above."
}
