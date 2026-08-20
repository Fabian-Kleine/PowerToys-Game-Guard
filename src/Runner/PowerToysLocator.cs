using System.Diagnostics;

namespace PowerToysGameGuard.Runner;

/// <summary>Finds PowerToys.exe, preferring the copy that is actually running.</summary>
internal static class PowerToysLocator
{
    internal const string RunnerProcessName = "PowerToys";

    /// <summary>The running runner process, or null when PowerToys is not up.</summary>
    public static Process? FindRunnerProcess()
    {
        try
        {
            return Process.GetProcessesByName(RunnerProcessName).FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Error("Failed to enumerate processes", ex);
            return null;
        }
    }

    /// <summary>
    /// Resolution order: the running process image, the cached path, then the two
    /// standard install locations. This machine has the per-user install.
    /// </summary>
    public static string? Discover(string? cachedPath)
    {
        using (Process? runner = FindRunnerProcess())
        {
            string? live = TryGetMainModulePath(runner);
            if (live is not null)
            {
                return live;
            }
        }

        if (!string.IsNullOrWhiteSpace(cachedPath) && File.Exists(cachedPath))
        {
            return cachedPath;
        }

        foreach (string candidate in KnownLocations())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? TryGetMainModulePath(Process? process)
    {
        if (process is null)
        {
            return null;
        }

        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception)
        {
            // Access denied happens if PowerToys is elevated and we are not.
            return null;
        }
    }

    private static IEnumerable<string> KnownLocations()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PowerToys",
            "PowerToys.exe");

        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "PowerToys",
            "PowerToys.exe");

        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "PowerToys",
            "PowerToys.exe");
    }
}
