<#
.SYNOPSIS
  Wraps the zip-based install (GameTimeLimiter.exe, games.json, install.ps1,
  uninstall.ps1) into a single self-extracting, self-running
  GameTimeLimiter-Setup.exe, using IExpress - a packaging tool built into
  every copy of Windows (C:\Windows\System32\iexpress.exe). No extra tools
  to install, no licensing to accept.

.USAGE
  Run from PowerShell, from this same folder:
    .\build-sfx.ps1

  This re-publishes the service and re-stages files every time (by calling
  make-package.ps1 internally), so it's always safe to re-run after a
  rebuild.
#>

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# ---- 1. Reuse make-package.ps1's publish + staging step ----
Write-Host "==> Publishing and staging files..." -ForegroundColor Cyan
& (Join-Path $scriptDir "make-package.ps1") | Out-Null

$zipStageDir = Join-Path $scriptDir "dist\GameTimeLimiter-Setup"
if (-not (Test-Path (Join-Path $zipStageDir "GameTimeLimiter.exe"))) {
    throw "Staged files not found at $zipStageDir - make-package.ps1 may have failed; check its output above."
}

# ---- 2. Build a second staging folder that also includes the bootstrap ----
$sfxStageDir = Join-Path $scriptDir "dist\GameTimeLimiter-SFX"
if (Test-Path $sfxStageDir) { Remove-Item -Recurse -Force $sfxStageDir }
New-Item -ItemType Directory -Force -Path $sfxStageDir | Out-Null

Copy-Item (Join-Path $zipStageDir "GameTimeLimiter.exe") (Join-Path $sfxStageDir "GameTimeLimiter.exe")
Copy-Item (Join-Path $zipStageDir "games.json") (Join-Path $sfxStageDir "games.json")
Copy-Item (Join-Path $zipStageDir "install.ps1") (Join-Path $sfxStageDir "install.ps1")
Copy-Item (Join-Path $zipStageDir "uninstall.ps1") (Join-Path $sfxStageDir "uninstall.ps1")
Copy-Item (Join-Path $scriptDir "sfx-bootstrap.cmd") (Join-Path $sfxStageDir "sfx-bootstrap.cmd")

# ---- 3. Generate the .SED directive file IExpress needs ----
$sedPath = Join-Path $scriptDir "GameTimeLimiter.sed"
$exePath = Join-Path $scriptDir "GameTimeLimiter-Setup.exe"
if (Test-Path $exePath) { Remove-Item $exePath }

$sedContent = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=%InstallPrompt%
DisplayLicense=%DisplayLicense%
FinishMessage=%FinishMessage%
TargetName=%TargetName%
FriendlyName=%FriendlyName%
AppLaunched=%AppLaunched%
PostInstallCmd=%PostInstallCmd%
AdminQuietInstCmd=%AdminQuietInstCmd%
UserQuietInstCmd=%UserQuietInstCmd%
SourceFiles=SourceFiles
[Strings]
InstallPrompt=
DisplayLicense=
FinishMessage=Game Time Limiter has been installed and started.
TargetName=$exePath
FriendlyName=Game Time Limiter Setup
AppLaunched=cmd /c sfx-bootstrap.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
FILE0="GameTimeLimiter.exe"
FILE1="games.json"
FILE2="install.ps1"
FILE3="uninstall.ps1"
FILE4="sfx-bootstrap.cmd"
[SourceFiles]
SourceFiles0=$sfxStageDir\
[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=
%FILE3%=
%FILE4%=
"@

Set-Content -Path $sedPath -Value $sedContent -Encoding ASCII

# ---- 4. Build the self-extracting exe ----
Write-Host "==> Building self-extracting installer with IExpress..." -ForegroundColor Cyan
iexpress /N $sedPath

if (Test-Path $exePath) {
    Write-Host ""
    Write-Host "==> Done: $exePath" -ForegroundColor Green
    Write-Host "    Double-click it to extract and install in one step."
    Write-Host "    It will prompt for administrator elevation automatically,"
    Write-Host "    the same way install.ps1 does on its own."
} else {
    throw "IExpress did not produce $exePath - check its output above."
}
