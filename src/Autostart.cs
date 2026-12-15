using Microsoft.Win32;

namespace PowerToysGameGuard;

/// <summary>
/// HKCU Run entry. Deliberately not a scheduled task and deliberately not elevated:
/// PowerToys itself runs as the normal user here, and an elevated guard could not
/// relaunch it back into the user context.
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PowerToysGameGuard";

    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to read the autostart entry", ex);
            return false;
        }
    }

    public static void SetEnabled(bool enabled, string? executable = null)
    {
        executable ??= AppPaths.ExecutablePath;

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
                ?? throw new InvalidOperationException("Cannot open the Run key");

            if (enabled)
            {
                key.SetValue(ValueName, $"\"{executable}\" --tray", RegistryValueKind.String);
                Log.Info($"Autostart enabled: {executable}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("Autostart disabled");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to update the autostart entry", ex);
        }
    }
}
