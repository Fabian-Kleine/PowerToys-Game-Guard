using System.Diagnostics;
using Microsoft.Win32;

namespace PowerToysGameGuard.Setup;

/// <summary>
/// The published single-file exe is its own installer. Run from anywhere other than the
/// install folder, it installs (or updates, or repairs) the per-user copy under
/// %LOCALAPPDATA%\Programs and starts that. Run from the install folder, it is the app.
///
/// Everything is per-user (HKCU, LOCALAPPDATA) so nothing needs elevation, which matters:
/// an elevated guard could not relaunch PowerToys into the user's context.
/// </summary>
internal static class Installer
{
    private const string ExeName = "PowerToysGameGuard.exe";
    private const string DisplayName = "PowerToys Game Guard";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerToysGameGuard";

    internal static string InstallDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "PowerToysGameGuard");

    internal static string InstalledExe => Path.Combine(InstallDirectory, ExeName);

    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        DisplayName + ".lnk");

    /// <summary>
    /// Decides whether this launch is an install/update/uninstall rather than a normal run.
    /// Returns true when it handled the launch and the process should exit.
    /// </summary>
    internal static bool TryHandle(string[] args)
    {
        if (HasArg(args, "--uninstall"))
        {
            Uninstall(quiet: HasArg(args, "--quiet"));
            return true;
        }

        if (HasArg(args, "--portable") || IsRunningFromInstallDirectory() || !IsSingleFile())
        {
            return false;
        }

        Install(quiet: HasArg(args, "--quiet"));
        return true;
    }

    private static void Install(bool quiet)
    {
        string source = AppPaths.ExecutablePath;
        Version newVersion = VersionOf(source);
        string newLabel = LabelOf(source);

        bool installed = File.Exists(InstalledExe);
        Version? oldVersion = installed ? VersionOf(InstalledExe) : null;
        string? oldLabel = installed ? LabelOf(InstalledExe) : null;

        if (!quiet)
        {
            string prompt = !installed
                ? $"Install {DisplayName} {newLabel} for your user account?\n\n" +
                  $"It goes to {InstallDirectory}, starts with Windows and gets a Start menu entry. " +
                  "No administrator rights are needed."
                : newVersion > oldVersion
                    ? $"Update {DisplayName} from {oldLabel} to {newLabel}?\n\n" +
                      "The running guard is closed (PowerToys is restored first) and restarted on the new version. " +
                      "Your settings are kept."
                    : newVersion == oldVersion
                        ? $"{DisplayName} {oldLabel} is already installed.\n\nReinstall it?"
                        : $"A newer version ({oldLabel}) is already installed.\n\n" +
                          $"Replace it with the older {newLabel}?";

            MessageBoxIcon icon = installed && newVersion < oldVersion ? MessageBoxIcon.Warning : MessageBoxIcon.Question;
            if (MessageBox.Show(prompt, DisplayName + " Setup", MessageBoxButtons.YesNo, icon) != DialogResult.Yes)
            {
                return;
            }
        }

        try
        {
            Log.Info(installed
                ? $"Setup: updating {oldLabel} -> {newLabel} from {source}"
                : $"Setup: installing {newLabel} from {source}");

            bool autostartWas = Autostart.IsEnabled();

            StopRunningInstances();
            CopyExecutable(source, InstalledExe);
            CreateShortcut();
            RegisterUninstallEntry(newLabel);

            // A fresh install turns autostart on; an update keeps the user's choice but
            // repoints it, since a portable copy may have registered its own path.
            if (!installed || autostartWas)
            {
                Autostart.SetEnabled(true, InstalledExe);
            }

            Log.Info($"Setup: {newLabel} installed to {InstallDirectory}");
        }
        catch (Exception ex)
        {
            Log.Error("Setup failed", ex);
            if (!quiet)
            {
                MessageBox.Show(
                    $"Setup failed: {ex.Message}\n\nDetails are in {AppPaths.LogFile}",
                    DisplayName + " Setup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            return;
        }

        // Fresh install: open settings so there is something to see besides a tray icon.
        // Update: back to the tray quietly, like autostart would.
        Process.Start(new ProcessStartInfo(InstalledExe, installed ? "--tray" : "--settings")
        {
            // Launch the way Explorer would, so the settings window opens shown and in front.
            UseShellExecute = true,
            WorkingDirectory = InstallDirectory,
        });

        if (installed && !quiet)
        {
            MessageBox.Show(
                $"{DisplayName} is now on {newLabel} and running in the tray.",
                DisplayName + " Setup",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private static void Uninstall(bool quiet)
    {
        if (!quiet && MessageBox.Show(
                $"Uninstall {DisplayName}?\n\nPowerToys is restored if the guard currently has it closed.",
                DisplayName + " Setup",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        Log.Info("Setup: uninstalling");
        StopRunningInstances();

        Autostart.SetEnabled(false);
        TryDelete(ShortcutPath);
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            Log.Error("Setup: failed to remove the uninstall entry", ex);
        }

        bool removeData = !quiet && MessageBox.Show(
            $"Also delete your settings and log?\n\n{AppPaths.DataDirectory}",
            DisplayName + " Setup",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question) == DialogResult.Yes;

        // The exe cannot delete the folder it is running from, so hand that to a
        // short-lived cmd that waits for this process to be gone.
        var targets = new List<string> { InstallDirectory };
        if (removeData)
        {
            targets.Add(AppPaths.DataDirectory);
        }

        string removals = string.Join(" & ", targets.Select(t => $"rmdir /s /q \"{t}\""));
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & {removals}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        });

        if (!quiet)
        {
            MessageBox.Show($"{DisplayName} was uninstalled.", DisplayName + " Setup",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>
    /// Asks every other guard process to exit (it restores PowerToys on the way out), then
    /// kills any that did not. A killed guard may leave PowerToys down, which is fine: the
    /// next start restores from state.json unconditionally. Versions before 1.2 do not
    /// listen for the quit signal and always take the kill path.
    /// </summary>
    private static void StopRunningInstances()
    {
        Process[] others = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName))
            .Where(p => p.Id != Environment.ProcessId)
            .ToArray();

        if (others.Length == 0)
        {
            return;
        }

        InstanceSignals.Signal(InstanceSignals.QuitEventName);

        foreach (Process p in others)
        {
            try
            {
                if (!p.WaitForExit(5000))
                {
                    Log.Warn($"Setup: guard pid {p.Id} did not exit on request, killing it");
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Setup: failed to stop guard pid {p.Id}", ex);
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    private static void CopyExecutable(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string staging = target + ".new";
        File.Copy(source, staging, overwrite: true);

        // A just-killed process can hold the image open for a moment longer.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(staging, target, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 20)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void CreateShortcut()
    {
        try
        {
            ShellLink.Create(ShortcutPath, InstalledExe, "--settings", InstallDirectory,
                "Close PowerToys while a fullscreen game runs");
        }
        catch (Exception ex)
        {
            // A missing Start menu entry is cosmetic; never fail the install over it.
            Log.Error("Setup: failed to create the Start menu shortcut", ex);
        }
    }

    private static void RegisterUninstallEntry(string version)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey, writable: true);
        key.SetValue("DisplayName", DisplayName);
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "Fabian Kleine");
        key.SetValue("DisplayIcon", $"\"{InstalledExe}\",0");
        key.SetValue("InstallLocation", InstallDirectory);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
        key.SetValue("URLInfoAbout", "https://github.com/Fabian-Kleine/PowerToys-Game-Guard");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }

    private static bool IsRunningFromInstallDirectory() =>
        string.Equals(
            Path.GetFullPath(AppPaths.ExecutablePath),
            Path.GetFullPath(InstalledExe),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Only a single-file publish is a self-contained installer: a plain build has its dll
    /// and runtime files next to the exe, and copying the exe alone would not run. Such
    /// builds (dotnet build, dotnet run) just run in place.
    /// </summary>
    private static bool IsSingleFile() =>
        !File.Exists(Path.Combine(AppContext.BaseDirectory, "PowerToysGameGuard.dll"));

    private static Version VersionOf(string exe)
    {
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    /// <summary>The human version, e.g. "1.2.0", without the "+commit" suffix the SDK appends.</summary>
    private static string LabelOf(string exe)
    {
        string? product = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
        if (string.IsNullOrWhiteSpace(product))
        {
            return VersionOf(exe).ToString(3);
        }

        int plus = product.IndexOf('+');
        return plus >= 0 ? product[..plus] : product;
    }

    private static bool HasArg(string[] args, string name) =>
        args.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Error($"Setup: failed to delete {path}", ex);
        }
    }
}
