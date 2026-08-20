using System.Text;

namespace PowerToysGameGuard;

/// <summary>
/// Rolling text log. Every state transition and every kill/relaunch goes here;
/// it is the only way to diagnose a false trigger or a failed restore after the fact.
/// </summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;

    private static readonly object Gate = new();
    private static bool _initialised;

    internal static void Init()
    {
        lock (Gate)
        {
            if (_initialised)
            {
                return;
            }

            try
            {
                AppPaths.EnsureDataDirectory();
                RollIfNeeded();
            }
            catch
            {
                // Logging must never take the app down.
            }

            _initialised = true;
        }

        Info($"===== PowerToys Game Guard started (pid {Environment.ProcessId}) =====");
    }

    internal static void Info(string message) => Write("INFO", message);

    internal static void Warn(string message) => Write("WARN", message);

    internal static void Error(string message, Exception? ex = null) =>
        Write("ERR ", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";

        lock (Gate)
        {
            try
            {
                AppPaths.EnsureDataDirectory();
                File.AppendAllText(AppPaths.LogFile, line, Encoding.UTF8);
            }
            catch
            {
                // Ignore: a locked or full disk must not break suppression logic.
            }
        }

        System.Diagnostics.Debug.Write(line);
    }

    /// <summary>Single rollover: log.txt becomes log.old.txt once it passes 1 MB.</summary>
    private static void RollIfNeeded()
    {
        var info = new FileInfo(AppPaths.LogFile);
        if (!info.Exists || info.Length < MaxBytes)
        {
            return;
        }

        string old = Path.Combine(AppPaths.DataDirectory, "log.old.txt");
        File.Delete(old);
        File.Move(AppPaths.LogFile, old);
    }
}
