<p align="center">
  <img src="assets/icon.png" alt="PowerToys Game Guard icon" width="96" height="96">
</p>

<h1 align="center">PowerToys Game Guard</h1>

<p align="center">
  <a href="https://github.com/Fabian-Kleine/PowerToys-Game-Guard/actions/workflows/build.yml"><img src="https://github.com/Fabian-Kleine/PowerToys-Game-Guard/actions/workflows/build.yml/badge.svg" alt="Build"></a>
</p>

A tray utility that closes PowerToys when a fullscreen application takes the foreground
and reopens it when you leave, so Alt+Space cannot open PowerToys Run mid-game.

PowerToys Run has no game-mode or fullscreen-suppression setting of its own (unlike
Command Palette or Quick Accent), so this fills that gap from the outside.

## Why it closes all of PowerToys

The PowerToys runner log records:

```
PowerToys Run hotkey is invoked from Centralized keyboard hook
```

That line is emitted by `PowerToys.exe`, not by `PowerToys.PowerLauncher.exe`. Alt+Space is
registered in the runner's centralized keyboard hook, so killing only the launcher would
leave the hotkey live and the runner would respawn the launcher anyway.

The runner *can* disable a single module without restarting, but only in response to JSON on
a named pipe whose name carries a per-launch random GUID, which an external tool cannot
address. `PowerToys.DSC.exe` does not expose PowerToys Run either. So the runner is the only
reliable lever.

The cost is that every module goes down for the duration of the game, and MouseWithoutBorders
drops its link and reconnects on restore.

## Download

Grab the latest [release](https://github.com/Fabian-Kleine/PowerToys-Game-Guard/releases).
Each one ships two single-file builds, both Windows x64, as a bare `.exe` and as a `.zip`:

| Asset | Size | Needs |
| --- | --- | --- |
| `...-win-x64-framework-dependent` | ~0.5 MB | .NET 9 Desktop Runtime (already installed if PowerToys 0.100+ runs) |
| `...-win-x64-self-contained` | ~46 MB | nothing |

Builds of untagged commits are also attached to every
[Actions run](https://github.com/Fabian-Kleine/PowerToys-Game-Guard/actions/workflows/build.yml)
as artifacts, though GitHub only lets signed-in users download those.

## Install and update

The downloaded exe is its own installer. Run it and confirm:

- **Not installed yet:** it copies itself to `%LOCALAPPDATA%\Programs\PowerToysGameGuard`, adds a
  Start menu entry and an *Apps & features* entry, turns on **Start with Windows** and opens the
  settings window.
- **Already installed:** it updates in place. The running guard is asked to exit (it reopens
  PowerToys on the way out), the exe is replaced, and the new version starts in the tray.
  Settings, exclusions and the autostart choice are kept. Running an older exe over a newer
  install asks before downgrading.

Everything is per-user, so no administrator rights are needed. Uninstall from *Settings > Apps*,
which also offers to delete settings and the log.

Windows SmartScreen will warn about an unsigned executable. Choose *More info* then
*Run anyway*, or build it yourself with the commands below.

To run without installing, pass `--portable`. Only single-file builds install themselves; a
plain `dotnet build` or `dotnet publish` output always runs in place.

The autostart entry is a normal, non-elevated `HKCU\...\CurrentVersion\Run` value. That is
deliberate: PowerToys itself runs non-elevated, and an elevated guard could not relaunch it
back into your user context.

## Tuning it safely

Turn on **Detection test mode** first. The guard then detects, logs and shows live status but
never touches PowerToys. Watch the **Live status** line while you switch between apps:

```
Foreground: chrome.exe | not fullscreen | excluded | watching
```

Build your exclusion list from what you see there, then turn test mode off.

## Exclusions

Anything on the list never triggers suppression. Matching is on process name,
case-insensitive, with or without the `.exe` suffix.

Four ways to add an entry:

* **Add from running apps** picks from processes that own a visible window.
* **Add manually** takes a typed process name.
* **Capture in 5 seconds** counts down and records whatever holds the foreground when it
  fires. This is the only practical way to add an exclusive-fullscreen game, which you
  cannot alt-tab away from without leaving fullscreen.
* **Exclude \<app\>** in the tray menu adds whatever is focused right now.

The defaults cover the shell surfaces that are fullscreen by definition (lock screen, Start
menu, task view) plus common browsers and video players, so fullscreen video does not close
PowerToys.

## Timing

* **Wait before closing** (default 3s): how long a fullscreen app must hold the foreground
  before PowerToys is closed. Absorbs launcher splash screens and mode switches.
* **Wait before reopening** (default 5s): how long the foreground must be non-fullscreen
  before PowerToys comes back. Absorbs brief alt-tabs and in-game resolution changes.
* **Force reopen after** (default 360 min, 0 = off): safety net if detection ever sticks.

## Crash safety

Losing the restore is the failure that actually hurts, so:

* `state.json` is written and flushed *before* PowerToys is killed.
* On startup, a leftover `suppressed: true` triggers an immediate unconditional restore. The
  state machine re-suppresses within the enter delay if a game really is still running. This
  covers a guard crash, a hard reboot and a killed session.
* Restore also runs on tray Exit, on process exit and on session end.

## Files

Everything lives in `%LOCALAPPDATA%\PowerToysGameGuard\`:

| File | Purpose |
| --- | --- |
| `settings.json` | Your settings. Hand-editable. |
| `state.json` | Present only while PowerToys is suppressed by the guard. |
| `log.txt` | Every state transition, kill and relaunch. Rolls over at 1 MB. |

## How detection works

A window counts as fullscreen when it has **no caption** and its rect covers its monitor's
full rect.

Both halves are needed. Geometry alone looks sufficient, on the theory that a maximised
window only fills the work area, but that is wrong twice over: a maximised window overhangs
the monitor rect by its border width, and on a monitor with no taskbar (any secondary monitor
under the common "taskbar on main display only" setting) the work area *is* the monitor rect.
So an ordinary maximised window there is geometrically identical to a fullscreen one.

The caption is the reliable discriminator, since fullscreen and borderless-fullscreen windows
have none. `WS_MAXIMIZE` is deliberately *not* used, because plenty of games implement
borderless fullscreen by maximising a caption-less window.

The live status line names which case it saw, so a window that does not trigger says why:

```
Foreground: claude.exe | maximised, not fullscreen | not excluded | watching
```

`SHQueryUserNotificationState` is used as an optional second signal (checkbox in settings) to
catch exclusive-fullscreen D3D cases where the window rect is unhelpful. It reports no
process, so the foreground window stays the source of truth for *which* app it is.

A single non-qualifying sample is ignored for one second before it counts. Menus, tooltips and
splash windows steal the foreground for a tick, and without that grace the countdown would
restart every time.

The guard is manifested per-monitor DPI aware. Without that, `GetWindowRect` would be
virtualised and never match the monitor rect on a scaled display.

## Command line

| Argument | Effect |
| --- | --- |
| `--tray` | Start to the tray without opening settings. Used by the autostart entry. |
| `--settings` | Open the settings window on launch. |
| `--portable` | Run this exe in place instead of installing it. |
| `--uninstall` | Remove the installed copy. Add `--quiet` to skip all prompts. |
| `--quiet` | With an install or update, skip the prompts. |

## Build

```
dotnet build src
dotnet publish src -c Release -o dist
```

A single-file publish additionally needs `nuget.org` configured as a package source, which
this machine does not currently have.
