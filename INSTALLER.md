# Building an installer (MSI) for GameTimeLimiter

This packages the service into a standard Windows `.msi` that:
- Copies `GameTimeLimiter.exe` and `games.json` to `C:\Program Files\GameTimeLimiter\`
- Registers the Windows Service (`GameTimeLimiterSvc`), set to start automatically
- Starts the service immediately after install
- On uninstall (via "Apps & Features" or `msiexec /x`), stops and fully
  removes the service and its files — no leftover manual `sc.exe delete`
  needed

It uses the [WiX Toolset v4](https://wixtoolset.org/), which is free and
open source and installs as a regular `dotnet` CLI tool, so there's no
separate GUI installer to download.

## 1. One-time setup

```powershell
dotnet tool install --global wix
```

(Requires the .NET 8 SDK, which you already have since you built the
service itself.)

### A note on WiX Toolset v7's licensing

Starting with WiX v7, the toolset requires you to explicitly accept its
"Open Source Maintenance Fee" (OSMF) EULA before it will run anything —
otherwise every command fails with `error WIX7015`. The source stays free,
and for non-commercial/personal projects **no fee is actually owed** (it
only applies once a project built with WiX earns over $10,000/year), but
the one-time acceptance step is mandatory regardless.

`build-installer.ps1` (below) runs this automatically and it's idempotent
(safe to run every time — WiX remembers the acceptance after the first
run), so you shouldn't need to think about this again. If you ever build
without that script, run it yourself first:

```powershell
wix eula accept wix7
```

Details: https://docs.firegiant.com/wix/osmf/

If you'd rather avoid this entirely, you can pin to WiX v5 or v6 instead
(before OSMF enforcement began), which don't require this step:
```powershell
dotnet tool install --global wix --version 5.0.2
```
(Everything else in this guide works the same either way.)

## 2. Build the installer

From the project folder (where `GameTimeLimiter.csproj`, `Package.wxs`, and
`build-installer.ps1` all live):

```powershell
.\build-installer.ps1
```

This runs `dotnet publish` (self-contained, single-file, same as before)
and then `wix build` to produce `GameTimeLimiterSetup.msi` in the same
folder.

## 3. Install / uninstall

```powershell
# Install (shows the standard Windows installer UI)
msiexec /i GameTimeLimiterSetup.msi

# Silent install (no UI) — handy for unattended/remote setup
msiexec /i GameTimeLimiterSetup.msi /qn

# Uninstall
msiexec /x GameTimeLimiterSetup.msi
```

Either way, the service is registered and started as part of install, and
the earlier manual `New-Service` / `sc.exe` steps from the main README are
no longer needed once you're installing via this MSI.

## Notes and gotchas

- **`UpgradeCode` in `Package.wxs` must never change** once you've shipped
  a version, or Windows will treat the next build as an unrelated product
  instead of an upgrade. Generate your own once with
  `[guid]::NewGuid()` in PowerShell, paste it in, and leave it alone after
  that. Bump the `Version` attribute for each new release instead.
- If you add files to the published output beyond `GameTimeLimiter.exe`
  and `games.json` (e.g. a `.pdb`, or a native dependency that couldn't be
  bundled into the single-file exe), add a matching
  `<Component><File .../></Component>` block in `Package.wxs` and reference
  its `Id` in the `<Feature>` element, or the MSI won't include it.
- The service account is `LocalSystem`, matching the manual install
  instructions in the main README — it has the privileges it needs to see
  and stop processes started by any logged-in user on the machine.
- Re-running `build-installer.ps1` after editing `games.json` defaults (in
  the project source) picks up those changes on the next publish; it
  doesn't preserve a previously-installed machine's edited `games.json` —
  that's expected, since reinstalling a service shouldn't silently discard
  a user's current config either, worth keeping in mind if you build a true
  upgrade flow later.
