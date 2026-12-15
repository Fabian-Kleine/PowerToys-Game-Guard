# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A WinForms tray app that kills the PowerToys runner while a fullscreen application holds the
foreground and relaunches it afterwards, so Alt+Space cannot open PowerToys Run mid-game.
Windows-only by nature: WinForms plus Win32 interop plus killing another process.

## Commands

```bash
dotnet build src                                  # debug build
dotnet build src -c Release -warnaserror          # what CI runs; keep warnings at zero
dotnet publish src -c Release -o dist             # local runnable output
```

There is **no test project**. Verification is manual and behavioural, see below.

Run it with `--settings` to open the settings window directly; `--tray` starts silently and is
what the autostart entry passes. A single-instance mutex means a second launch just exits.

Single-file publish (`-r win-x64 -p:PublishSingleFile=true`) needs `nuget.org` as a package
source to restore `Microsoft.NET.ILLink.Tasks`. CI has it; a machine with only the Visual Studio
offline source does not, and will fail with NU1101. Add `--source https://api.nuget.org/v3/index.json`
for a one-off without touching global NuGet config.

The single-file exe is also its own installer and updater (`Setup/Installer.cs`, runs before the
mutex in `Program.Main`): launched from anywhere but `%LOCALAPPDATA%\Programs\PowerToysGameGuard`
it installs or updates the per-user copy there and starts that. Non-single-file builds (`dotnet
build`, plain `dotnet publish`) skip this and run in place, as does `--portable`, so the commands
above are unaffected. Testing setup touches the real HKCU Run key, Uninstall key and Start menu.

Releases are cut by pushing a `v*` tag. `.github/workflows/build.yml` gates the release step on
`github.ref_type == 'tag'`, so pushes to `main` produce Actions artifacts only, never a Release.

## Testing changes to detection

Never test detection by letting it kill PowerToys repeatedly. Set `detectionTestMode` in
`%LOCALAPPDATA%\PowerToysGameGuard\settings.json`, which makes the engine run the full state
machine and log every transition while never touching PowerToys.

`%LOCALAPPDATA%\PowerToysGameGuard\log.txt` records every state transition, kill and relaunch,
and is the primary verification surface. The settings window's live status line is the second.

Two probe shapes matter, and a change to detection needs both:

- **Must trigger**: a caption-less window covering a monitor (`FormBorderStyle = None`), which is
  how borderless-fullscreen games look.
- **Must NOT trigger**: an ordinary framed window maximised on a monitor with no taskbar. This is
  the regression case, see the detection note below.

Foreground-lock makes a background process unable to raise its own window, so a probe script must
press and release ALT before `SetForegroundWindow` or it silently never takes the foreground and
the test passes for the wrong reason.

## Architecture

Flow: `Program` → `TrayContext` (owns tray icon, menu, settings window) → `SuppressionEngine`
(state machine) → `FullscreenDetector` (what is the foreground, is it fullscreen) and
`PowerToysController` (kill and relaunch).

### Why the whole runner is killed

Alt+Space is registered in **`PowerToys.exe`'s centralized keyboard hook**, not in
`PowerToys.PowerLauncher.exe`. Killing only the launcher leaves the hotkey live and the runner
respawns the launcher. The runner can disable one module live, but only over a named pipe whose
name carries a per-launch random GUID, and `PowerToys.DSC.exe` does not expose PowerToys Run. So
the runner is the only lever available from outside. Do not "optimise" this back to a targeted kill.

`PowerToysController.SweepModules` is required, not defensive: modules get `-powerToysPid` and are
supposed to self-exit when the runner dies, but CmdPal and MouseWithoutBorders observably do not.
`PowerToys.MouseWithoutBordersService` is explicitly skipped (SYSTEM service, meant to persist).

### The detection rule

A window is fullscreen when it has **no caption** *and* its rect covers the full monitor rect.

Geometry alone is not sufficient, and the obvious reasoning that a maximised window only fills the
work area is wrong twice: a maximised window overhangs the monitor rect by its border width, and on
a monitor with no taskbar (any secondary monitor under "taskbar on main display only") the work area
*is* the monitor rect. The caption is the discriminator. Deliberately **not** `WS_MAXIMIZE`, because
games often implement borderless fullscreen by maximising a caption-less window.

`SHQueryUserNotificationState` is an optional second signal for exclusive-fullscreen D3D. It reports
no process, so the foreground window stays the source of truth for *which* app it is.

Exclusions match on **process name**, never full path: `QueryFullProcessImageName` returns
ACCESS_DENIED for an elevated game while the guard runs as a normal user.

### State machine

`Normal → PendingSuppress → Suppressed → PendingRestore → Normal`, driven by a WinForms timer plus
an `EVENT_SYSTEM_FOREGROUND` hook that only requests an evaluation. All engine state stays on the UI
thread. The hook delegate is held in a field so the GC cannot collect it.

A non-qualifying sample shorter than `DisqualifyGraceMs` is ignored. Menus, tooltips and splash
windows steal the foreground for a tick, and without that grace the enter countdown restarts every
time and the phase oscillates.

### Crash-safety contract

Losing the restore is the failure that actually hurts, because PowerToys stays dead silently. The
invariants:

- `state.json` is written and flushed **before** the kill, never after.
- Startup restores unconditionally on a leftover `suppressed: true`; the state machine re-suppresses
  within the enter delay if a game really is still running.
- Restore is wired to tray Exit, `ProcessExit` and `SessionEnding`.
- `Restore` keeps the state file when relaunch fails, so the next start retries.

Anything that adds an exit path must keep restore attached to it. Setup stops a running guard
by setting the named event `Local\PowerToysGameGuard.Quit`, which goes through the tray Exit path,
and only kills it after 5 s (or for pre-1.2 guards that do not listen), relying on the startup
restore above.

## Gotchas

- **Namespace `Runner`, not `Control`.** A `PowerToysGameGuard.Control` namespace collides with
  `System.Windows.Forms.Control` and breaks every UI file with CS0118.
- **DPI awareness lives in `app.manifest`**, not `ApplicationHighDpiMode`. It must apply before
  managed code runs or `GetWindowRect` is virtualised on scaled displays and never matches the
  monitor rect. `WFO0003` is suppressed in the csproj for exactly this reason; do not "fix" it by
  moving the setting.
- **Autostart must stay non-elevated** (`asInvoker` in the manifest, HKCU Run key). PowerToys runs
  as the normal user; an elevated guard could not relaunch it into the user's context.
- Forms are built in code, not with the designer.
- Tray icons are drawn at runtime in `TrayIcons`, since their colour carries the state. `GetHicon`
  handles are tracked and destroyed. The one binary asset is the app icon, `src/Assets/app.ico`
  (made in Icon Composer; 16 to 64 px as 32-bit bitmaps, 256 px as PNG): the exe's
  `ApplicationIcon`, and embedded as a resource for the settings window's title bar (`TrayIcons.App`). `assets/icon.png` is the same icon at 256 px for the README, outside `src/` so it stays out of the build.
