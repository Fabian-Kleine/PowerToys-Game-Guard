namespace PowerToysGameGuard;

/// <summary>All guard state lives under %LOCALAPPDATA%\PowerToysGameGuard.</summary>
internal static class AppPaths
{
    internal static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PowerToysGameGuard");

    internal static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    internal static string StateFile => Path.Combine(DataDirectory, "state.json");

    internal static string LogFile => Path.Combine(DataDirectory, "log.txt");

    internal static void EnsureDataDirectory() => Directory.CreateDirectory(DataDirectory);

    /// <summary>Path of the running guard executable, for the autostart registry value.</summary>
    internal static string ExecutablePath =>
        Environment.ProcessPath ?? System.Reflection.Assembly.GetEntryAssembly()!.Location;
}
