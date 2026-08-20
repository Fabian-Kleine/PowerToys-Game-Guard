using System.Diagnostics;
using PowerToysGameGuard.Config;

namespace PowerToysGameGuard.Runner;

/// <summary>
/// Kills and relaunches the PowerToys runner.
///
/// Why the whole runner and not just PowerToys.PowerLauncher.exe: the runner log shows
/// "PowerToys Run hotkey is invoked from Centralized keyboard hook", emitted by
/// PowerToys.exe. Alt+Space is registered in the runner, so killing only the launcher
/// would leave the hotkey live and the runner would respawn the launcher anyway.
/// </summary>
internal sealed class PowerToysController
{
    private readonly SettingsStore _settings;
    private readonly StateStore _state;

    /// <summary>Serialises suppress/restore so overlapping triggers cannot interleave.</summary>
    private readonly object _gate = new();

    public PowerToysController(SettingsStore settings, StateStore state)
    {
        _settings = settings;
        _state = state;
    }

    /// <summary>True when our own state file says we took PowerToys down.</summary>
    public bool IsSuppressed => _state.Read() is { Suppressed: true };

    /// <summary>When suppression started, for the max-duration safety net.</summary>
    public DateTime? SuppressedSinceUtc => _state.Read() is { Suppressed: true } s ? s.SinceUtc : null;

    // ---- suppress ----------------------------------------------------------

    public bool Suppress(string triggerProcess)
    {
        lock (_gate)
        {
            using Process? runner = PowerToysLocator.FindRunnerProcess();
            if (runner is null)
            {
                Log.Info("Suppress skipped: PowerToys is not running");
                return false;
            }

            string? path = PowerToysLocator.TryGetMainModulePath(runner)
                ?? PowerToysLocator.Discover(_settings.Current.RunnerPath);

            if (path is null)
            {
                Log.Warn("Suppress aborted: cannot resolve PowerToys.exe, refusing to kill something we cannot restart");
                return false;
            }

            // Cache the path so a later restore works even though the process is gone.
            if (!string.Equals(_settings.Current.RunnerPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Update(s => s.RunnerPath = path);
            }

            // Written and flushed BEFORE the kill: a crash between here and the restore
            // must still be recoverable on the next start.
            _state.Write(new GuardState
            {
                Suppressed = true,
                RunnerPath = path,
                SinceUtc = DateTime.UtcNow,
                TriggerProcess = triggerProcess,
            });

            Log.Info($"Suppressing PowerToys (trigger: {triggerProcess}, runner pid {runner.Id}, path {path})");

            try
            {
                runner.Kill();
                if (!runner.WaitForExit(5000))
                {
                    Log.Warn("Runner did not exit within 5s");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Failed to kill the PowerToys runner", ex);
            }

            SweepModules();
            return true;
        }
    }

    /// <summary>
    /// Modules are launched with -powerToysPid and normally self-exit when the runner
    /// dies, but do not assume it: a straggler keeps its hotkeys alive and the next
    /// runner start would produce duplicates.
    /// </summary>
    private static void SweepModules()
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        DateTime graceUntil = DateTime.UtcNow.AddSeconds(2);

        while (DateTime.UtcNow < deadline)
        {
            List<Process> remaining = FindModuleProcesses();
            if (remaining.Count == 0)
            {
                return;
            }

            if (DateTime.UtcNow < graceUntil)
            {
                // Give them a moment to notice the runner is gone and exit cleanly.
                DisposeAll(remaining);
                Thread.Sleep(250);
                continue;
            }

            foreach (Process p in remaining)
            {
                try
                {
                    Log.Info($"Force killing straggler {p.ProcessName} (pid {p.Id})");
                    p.Kill();
                    p.WaitForExit(2000);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not kill straggler: {ex.Message}");
                }
                finally
                {
                    p.Dispose();
                }
            }
        }

        List<Process> stubborn = FindModuleProcesses();
        if (stubborn.Count > 0)
        {
            Log.Warn("Still running after sweep: " + string.Join(", ", stubborn.Select(p => p.ProcessName)));
            DisposeAll(stubborn);
        }
    }

    private static List<Process> FindModuleProcesses()
    {
        var result = new List<Process>();

        try
        {
            foreach (Process p in Process.GetProcesses())
            {
                if (IsPowerToysModule(p.ProcessName))
                {
                    result.Add(p);
                }
                else
                {
                    p.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to enumerate module processes", ex);
        }

        return result;
    }

    /// <summary>
    /// The MouseWithoutBorders service runs as SYSTEM, is meant to persist, and the
    /// kill would fail anyway. Everything else in the PowerToys family is fair game.
    /// </summary>
    private static bool IsPowerToysModule(string processName)
    {
        if (string.Equals(processName, "PowerToys.MouseWithoutBordersService", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(processName, "PowerToys", StringComparison.OrdinalIgnoreCase)
            || processName.StartsWith("PowerToys.", StringComparison.OrdinalIgnoreCase)
            || processName.StartsWith("Microsoft.CmdPal.", StringComparison.OrdinalIgnoreCase);
    }

    // ---- restore -----------------------------------------------------------

    /// <summary>
    /// Relaunches the runner if our state file says we took it down. The runner brings
    /// its own modules back from its settings.json, so nothing needs replaying here.
    /// </summary>
    public bool Restore(string reason)
    {
        lock (_gate)
        {
            GuardState? state = _state.Read();
            if (state is not { Suppressed: true })
            {
                return false;
            }

            using (Process? existing = PowerToysLocator.FindRunnerProcess())
            {
                if (existing is not null)
                {
                    Log.Info("Restore not needed: PowerToys is already running");
                    _state.Clear();
                    return false;
                }
            }

            string? path = state.RunnerPath is not null && File.Exists(state.RunnerPath)
                ? state.RunnerPath
                : PowerToysLocator.Discover(_settings.Current.RunnerPath);

            if (path is null)
            {
                Log.Error("Restore failed: cannot find PowerToys.exe. Start it manually.");
                _state.Clear();
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
                });

                Log.Info($"Restored PowerToys ({reason}) from {path}");
                _state.Clear();
                return true;
            }
            catch (Exception ex)
            {
                // Deliberately keep the state file so the next start retries.
                Log.Error($"Restore failed ({reason})", ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Startup crash-safety. If we left PowerToys down, bring it back unconditionally.
    /// The engine will re-suppress within the enter delay if a game really is still up.
    /// </summary>
    public void RestoreOnStartup()
    {
        if (_state.Read() is { Suppressed: true } state)
        {
            Log.Warn($"Found a stale suppression from {state.SinceUtc:u} (trigger: {state.TriggerProcess}), restoring");
            Restore("stale suppression at startup");
        }
    }

    /// <summary>Best-effort restore for process exit and session end. Never throws.</summary>
    public void RestoreQuiet(string reason)
    {
        try
        {
            Restore(reason);
        }
        catch (Exception ex)
        {
            Log.Error("Quiet restore failed", ex);
        }
    }

    private static void DisposeAll(IEnumerable<Process> processes)
    {
        foreach (Process p in processes)
        {
            p.Dispose();
        }
    }
}
