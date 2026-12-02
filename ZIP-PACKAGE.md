# Zip + PowerShell install (alternative to the MSI installer)

This is a lighter-weight alternative to the WiX-based MSI installer
(`INSTALLER.md`) - no extra tooling to install, no licensing anything to
accept, just a zip containing the exe and two scripts. The tradeoff: no
"Apps & Features" uninstall entry, and no double-click installer UI - the
person running it works from PowerShell instead.

## 1. Build the package

From the project folder (where `GameTimeLimiter.csproj`, `install.ps1`,
`uninstall.ps1` and `make-package.ps1` all live):

```powershell
.\make-package.ps1
```

This publishes the service (self-contained, single-file) and produces
`GameTimeLimiter-Setup.zip`, containing:
- `GameTimeLimiter.exe`
- `games.json`
- `install.ps1`
- `uninstall.ps1`

## 2. Install (on the target machine)

1. Extract the zip somewhere (the exact location doesn't matter - the
   scripts copy files into `C:\Program Files\GameTimeLimiter` themselves).
2. Right-click `install.ps1` -> **Run with PowerShell**. It detects if it
   isn't already running elevated and automatically re-launches itself
   with an administrator prompt - no need to manually open an elevated
   PowerShell window first.
   - If Windows blocks it as an unsigned script, either click through the
     one-time warning, or run `Unblock-File .\install.ps1` first (same fix
     as covered earlier for `build-installer.ps1`).
3. The script copies the files, registers `GameTimeLimiterSvc` as
   `LocalSystem` with automatic start, and starts it immediately.

**Reinstalling/upgrading:** running `install.ps1` again (e.g. after a new
build) safely stops and replaces the old service, and copies in the new
exe - but it deliberately does **not** overwrite an existing
`C:\Program Files\GameTimeLimiter\games.json`, so any tracked/excluded
games or limit changes you've made on that machine survive an upgrade.

## 3. Uninstall

Right-click `uninstall.ps1` -> **Run with PowerShell** (same auto-elevation
behavior). This stops and removes the service and deletes the installed
files in `C:\Program Files\GameTimeLimiter`.

By default it leaves `C:\ProgramData\GameTimeLimiter` (usage history, the
detection cache, and `service.log`) in place. To wipe that too:

```powershell
.\uninstall.ps1 -RemoveData
```

## Notes

- Both scripts self-elevate via UAC, so there's no separate step to "open
  PowerShell as Administrator" first - just double-click/right-click and
  approve the prompt.
- This method produces no entry in Windows' "Apps & Features" list, since
  there's no real installer package behind it - just files and scripts.
  If you need that (or need MSI specifically for deployment tooling like
  Group Policy, SCCM, or Intune), use the MSI path in `INSTALLER.md`
  instead.
- `make-package.ps1` can safely be re-run any time you rebuild - it always
  regenerates `GameTimeLimiter-Setup.zip` from scratch.

## Option: a single self-extracting .exe instead of a zip

If you'd rather hand someone one double-clickable file instead of a zip
they have to extract first, `build-sfx.ps1` wraps the same install into a
self-extracting `GameTimeLimiter-Setup.exe`, using **IExpress** - a
packaging tool built into every copy of Windows
(`C:\Windows\System32\iexpress.exe`). No extra tool to install, nothing to
license.

```powershell
.\build-sfx.ps1
```

This re-runs `make-package.ps1` internally (so it's always building from a
fresh publish) and produces `GameTimeLimiter-Setup.exe` in the same
folder. Double-clicking it extracts the files to a temp folder and runs
`install.ps1` automatically - same self-elevating UAC prompt, same
reinstall-preserves-your-`games.json` behavior as running `install.ps1`
directly.

**What `build-sfx.ps1` does under the hood**, in case you want to modify
it: it stages the four files plus `sfx-bootstrap.cmd` into
`dist\GameTimeLimiter-SFX`, generates a `.SED` directive file (IExpress's
plain-text config format) describing those files and what to run after
extraction, then calls `iexpress /N GameTimeLimiter.sed` to build the exe
non-interactively.

The one non-obvious piece is `sfx-bootstrap.cmd`: IExpress deletes its
extraction temp folder as soon as the launched command's *top-level*
process exits. `install.ps1` elevates itself by spawning a separate,
independent UAC-prompted process and then returning immediately - without
the bootstrap step, IExpress could delete the extracted files before the
real, still-running elevated install finishes reading them. The bootstrap
script copies everything to a stable `%TEMP%\GameTimeLimiterSetupStage`
folder first, then launches `install.ps1` from there, which sidesteps the
race entirely.

**Known caveats of this approach:**
- IExpress doesn't support digitally signing the resulting exe. An
  unsigned, self-extracting exe that then runs PowerShell is a fairly
  common pattern for both legitimate installers and malware, so some
  antivirus products or Windows SmartScreen may flag or warn about it more
  readily than a plain zip. If that happens to someone you send it to,
  they can click through the warning (same as the "unsigned script"
  warnings you hit earlier), or you can fall back to the plain zip method
  above, which trips this far less often.
- Still no "Apps & Features" uninstall entry - same limitation as the zip
  method, since under the hood it's running the exact same `install.ps1`.
