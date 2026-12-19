# GameTimeLimiter

A Windows Service that tracks cumulative time spent in a configurable list of
game processes and kills them once a daily limit (default 6 hours) is hit,
then blocks any further launches of those games until the next day.

## How it works

- Polls the running process list every `pollIntervalSeconds` (default 10s).
- If any process name in `games.json` is running, adds the elapsed time to
  today's running total (stored in
  `C:\ProgramData\GameTimeLimiter\usage.json`).
- Once the total reaches `dailyLimitMinutes`, it kills those processes and
  sets a `blockedForToday` flag — so even relaunching the game gets it killed
  again immediately on the next poll.
- The counter resets automatically at local midnight.
- Processes listed in `neverKillProcessNames` (Steam itself, by default)
  are never terminated, even if they're also in `processNames` and the
  daily limit has been hit — only the actual games get stopped, so you
  keep access to the launcher itself (friends list, library, downloads,
  etc.) regardless of the limit. See "games.json structure" below.
- Runs as a Windows Service: no window, no taskbar icon, no tray icon. It
  starts automatically with Windows and keeps running whether or not anyone
  is logged in. Logs go to `C:\ProgramData\GameTimeLimiter\service.log` for
  your own troubleshooting — not shown to the user.

## 1. Build

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```powershell
cd GameTimeLimiter
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

This produces a single `GameTimeLimiter.exe` (plus `games.json`) under
`bin\Release\net8.0-windows\win-x64\publish\`.

## 2. Edit games.json

Copy the published folder somewhere permanent, e.g.
`C:\Program Files\GameTimeLimiter\`, and edit `games.json` there. See the
"games.json structure" section below for the full schema.

Add the process name (no `.exe`, lowercase) of any game you want tracked.
You can find a running game's process name in Task Manager's "Details" tab.
Changes to this file take effect on the next poll — no restart needed.

## Auto-detecting new games

The service can optionally identify new games on its own instead of you
having to add every process name by hand:

- On a slower cadence (`autoDetectIntervalSeconds`, default every 2 minutes,
  independent of the main tracking loop), it looks at currently running
  processes that have a visible window and aren't already tracked or on the
  `excludedProcessNames` skip-list.
- For each unrecognized one, it reads the program's display name (from the
  exe's embedded "Product Name", falling back to the window title) and
  checks that name against **Steam's public, keyless store-search API**
  (`store.steampowered.com/api/storesearch`) — no account or API key needed.
- If the name is a close match to a real Steam store listing, the process
  name is added to `processNames` in `games.json` automatically, and it
  starts being tracked/limited from then on.
- If it's **not** a match, the process name is instead added to
  `excludedProcessNames` in `games.json` automatically. This means every
  process is checked against Steam **at most once, ever** — once it's been
  ruled out, it's permanently filtered out of future detection passes and
  never looked up again. (This is also recorded in
  `C:\ProgramData\GameTimeLimiter\detection-cache.json` as a same-run audit
  trail, but the `games.json` entry is what actually prevents re-checking.)
  If the detector ever gets one wrong, just delete that entry from
  `excludedProcessNames` by hand to let it be reconsidered.

**Coverage limitation:** this only recognizes games that are listed on
Steam. It will correctly catch most PC games sold through Steam, but it
won't catch games that are Steam-absent or that use a generic/obfuscated
process name (some launcher-wrapped or console-style titles). Manually
adding entries to `processNames` remains the reliable fallback for anything
it misses.

**Why candidate-selection doesn't use "has a visible window":** an earlier
version of this filtered for processes with a visible window
(`MainWindowHandle`), as a proxy for "something the user is actively
running." That doesn't work here: the service runs as `LocalSystem` in
Windows Session 0, which is isolated from your interactive desktop session
(Session 1+), so window handles for anything on your actual screen are
invisible to it — `MainWindowHandle` is always zero from a Session-0
process, regardless of what's really running. Candidate-selection instead
uses `Process.SessionId` (not session 0) plus skipping anything launched
from the Windows system folder, both of which work fine across the
session boundary.

### Fixed: a false-positive bug that could misidentify ordinary apps as games

An earlier version of the Steam-matching logic scored any "one name is a
substring of the other" pair as a strong match, regardless of how different
their overall lengths were. That's dangerous for short, generic display
names: Steam has a real listing called "Claude Monet - The Water Lily
Obsession," and normalized, that title literally contains the word
"claude" - which caused the Claude desktop app to get auto-flagged as a
game, start accumulating time against the daily limit, and eventually get
killed once that (wrongly inflated) total crossed the cap.

This is fixed: the substring shortcut is gone (plain edit-distance scoring
naturally rates length-mismatched containment low), the match threshold is
stricter, and matches are also filtered to Steam's own `"type": "game"`
field. A set of common AI/dev/productivity tools (including `claude`) are
also now in the default `excludedProcessNames` as defense-in-depth,
regardless of matching quality.

**If you already hit this:** edit your installed `games.json` directly -
remove the wrongly-added entry from `processNames` (check
`service.log` for the exact process name it logged under "Auto-detected
game"), and optionally add it to `excludedProcessNames` too so it's never
reconsidered. No service restart is needed; config changes take effect on
the next poll. If today's usage total is already inflated and you don't
want to wait for the midnight reset, you can also delete
`C:\ProgramData\GameTimeLimiter\usage.json` - it regenerates safely at
zero on the next poll.

### Fixed: sleep/hibernate or clock changes could inflate the counter

The time-tracking loop now caps how much time a single poll can credit. If
your machine sleeps or hibernates while a tracked game's process is still
"running" (common - many games don't fully exit on sleep), the next poll
after waking used to credit the *entire* sleep duration as played time,
since it was just measuring wall-clock time since the last check. It's now
capped to one normal poll interval's worth per tick, with a warning logged
whenever a larger-than-expected gap (or a backward clock jump) is
detected, so a multi-hour sleep can no longer silently fill up the daily
limit.

### Periodic full process report

Every `processReportIntervalMinutes` (default 30), the service logs a
snapshot of every currently running process to
`C:\ProgramData\GameTimeLimiter\service.log`: its running time (how long
that process has actually been running, taken from the process itself -
not a counter the service maintains) and whether it's classified as a
tracked game. Classification uses the exact same rule as enforcement
itself - a process is "GAME (tracked)" if its name is in `processNames`,
otherwise "not a game" - so this report always reflects what's really
counting toward the daily limit, not a separate guess. It looks like this:

```
=== Process report (2026-12-03 14:30:05) - 42 unique process name(s) ===
PROCESS                        RUNNING TIME    INSTANCES  CLASSIFICATION
chrome                         5h 12m          x14        not a game
explorer                       8h 02m                     not a game
steam                          3h 45m                     GAME (tracked)
cs2                            1h 20m                     GAME (tracked)
discord                        4h 55m                     not a game
...
=== End process report ===
```

Processes the service can't read a start time for (some protected/system
processes, or ones owned by a different user session) are left out of the
report rather than shown with a guessed value. Multiple instances of the
same process name (common for browsers) are collapsed into one row,
showing the longest-running instance's uptime and an instance count.

### Confirming it's actually working (debug logging)

Every process the detector looks at — tracked, excluded, skipped, or sent
to Steam — gets a line in `C:\ProgramData\GameTimeLimiter\service.log`,
prefixed `Analyzing process:`. To confirm it's alive, tail the log while a
game (or any unrecognized app) is running:

```powershell
Get-Content "C:\ProgramData\GameTimeLimiter\service.log" -Wait -Tail 50
```

You should see, every `autoDetectIntervalSeconds` (default 2 minutes),
one `Analyzing process: ...` line per running process stating why it was
skipped (already tracked / excluded / session 0 / system folder), and for
anything new, a line like:

```
Analyzing process: 'somegame' -> checking Steam store search for 'Some Game Title'...
```

followed immediately by either an "Auto-detected game" or "not recognized
as a game" line. If you never see any `checking Steam store search for`
lines at all, either every running process is already tracked/excluded, or
`autoDetectEnabled` is set to `false` in `games.json`.

**Privacy/network note:** this feature sends the display name of
unrecognized, visibly-running programs (not personal data — just app names
like "Hollow Knight") to Steam's public search endpoint over HTTPS, in
order to classify them. If you'd rather it never did that, set
`"autoDetectEnabled": false` in `games.json` and keep maintaining
`processNames` manually — everything else in the service works identically
either way.

## games.json structure

```json
{
  "dailyLimitMinutes": 360,
  "pollIntervalSeconds": 10,
  "autoDetectEnabled": true,
  "autoDetectIntervalSeconds": 120,
  "processNames": ["steam", "epicgameslauncher", "robloxplayerbeta"],
  "excludedProcessNames": ["chrome", "discord", "spotify"]
}
```

- `dailyLimitMinutes` — total daily cap across all tracked games combined.
- `pollIntervalSeconds` — how often the time-tracking loop checks for
  running tracked games (default 10s).
- `autoDetectEnabled` — turn the Steam-lookup auto-detection on/off.
- `autoDetectIntervalSeconds` — how often the detector scans for new
  unrecognized foreground apps (default 120s; minimum enforced is 30s).
- `processNames` — the authoritative tracked/limited list. Auto-detection
  appends to this list; you can also edit it by hand at any time.
- `excludedProcessNames` — apps that should never be auto-checked or
  auto-added (a sensible default list of common non-game software ships
  with the config; add your own as needed).
- `neverKillProcessNames` — processes that are never terminated by the
  service, even if they're tracked in `processNames` and the daily limit
  has been hit. Steam itself ships here by default: Steam can still be
  tracked and count toward the daily limit if it's in `processNames`, but
  the launcher process itself is never killed — only the actual games
  running under it are. Add other launchers here (Epic, Battle.net, etc.)
  if you want the same behavior for them.

### Fixed: a real detection miss for engine-based indie games (e.g. Black Souls)

If auto-detection fails to recognize a game that you've confirmed really is
listed on Steam, the most likely cause is a mismatch between the process's
embedded "Product Name" metadata and its actual Steam title - common for
games built on generic engines/toolkits (RPG Maker, some Unity/Godot
exports), which often stamp the *engine's* name (e.g. "RPG Maker MZ") into
that metadata field rather than the game's own title. That sent the lookup
searching Steam for completely the wrong term.

This is now handled with a fallback: if searching by the embedded display
name finds no match, the detector retries once using the raw process/exe
name instead, which is often much closer to the real title (e.g. an exe
literally named `BlackSouls.exe` searches far better than a ProductName of
"RPG Maker MZ" would have). Check `service.log` for a
`retrying with the raw process name` line to see this in action.

This isn't foolproof: some of these engines export a fully generic
executable name too (`Game.exe` is a common RPG Maker default), and a
search for "game" won't reliably find anything specific. If a game you
know is on Steam still isn't picked up automatically after this fix, the
reliable fix remains adding its process name to `processNames` by hand -
check Task Manager's "Details" tab for the exact name while it's running.

**If a game was already wrongly marked as "not a game" before this fix**
(and is therefore now sitting in `excludedProcessNames`, which is
permanent until undone - see the auto-detection section above): remove
that entry from `excludedProcessNames` in `games.json` to let the detector
reconsider it with the improved logic, or just add it to `processNames`
directly for an immediate, guaranteed fix.

## 3. Install as a service (run PowerShell as Administrator)

```powershell
New-Service -Name "GameTimeLimiterSvc" `
  -BinaryPathName "C:\Program Files\GameTimeLimiter\GameTimeLimiter.exe" `
  -DisplayName "Game Time Limiter" `
  -StartupType Automatic

Start-Service GameTimeLimiterSvc
```

(Equivalent with `sc.exe`:
`sc create GameTimeLimiterSvc binPath= "C:\Program Files\GameTimeLimiter\GameTimeLimiter.exe" start= auto`)

The service runs as `LocalSystem` by default, which has enough privilege to
see and kill processes started by any logged-in user on the machine.

## 4. Uninstall

```powershell
Stop-Service GameTimeLimiterSvc
sc.exe delete GameTimeLimiterSvc
```

## Important limitations to know about

- **This is enforcement by polling, not a kernel-level lock.** A
  technically capable user (e.g. an older teenager, not a young child) could
  in principle stop the service if they have admin rights, rename the game's
  exe to dodge the name match, or otherwise work around it. For a
  determined adult user on their own admin account, no tamper-proof
  solution exists purely in software — true enforcement needs either a
  separate restricted (non-admin) user account for the player, or a
  dedicated commercial parental-control product with its own protected
  driver.
- To harden this meaningfully: run the player under a **standard (non-admin)
  Windows account**, and set the service's permissions so only an
  administrator account can stop/modify it (`sc sdset`), and restrict write
  access to `C:\ProgramData\GameTimeLimiter\` so the player account can't
  edit `usage.json` directly.
- It only recognizes games whose process name you've added to `games.json`.
  There's no reliable universal way to auto-detect "is this a game" — new
  games need a one-line addition to the list.
- Playtime is tracked in real time (wall-clock), not CPU time, so a paused/
  minimized game still counts if its process is running.
