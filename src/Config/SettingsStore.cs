using System.Text.Json;

namespace PowerToysGameGuard.Config;

/// <summary>Loads and atomically saves <see cref="AppSettings"/>.</summary>
internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public AppSettings Current { get; private set; } = new();

    /// <summary>Raised after a save so the engine can pick up new timings.</summary>
    public event Action? Changed;

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                string json = File.ReadAllText(AppPaths.SettingsFile);
                Current = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                Current.Sanitise();
                Log.Info($"Settings loaded ({Current.ExcludedProcesses.Count} exclusions)");
                return;
            }

            Log.Info("No settings file, writing defaults");
            Current = new AppSettings();
            Save(Current);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load settings, falling back to defaults", ex);
            Current = new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        settings.Sanitise();
        Current = settings;

        try
        {
            AppPaths.EnsureDataDirectory();
            WriteAtomic(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, Options));
            Log.Info("Settings saved");
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save settings", ex);
        }

        Changed?.Invoke();
    }

    /// <summary>Mutates and persists in one step, for small tray-menu edits.</summary>
    public void Update(Action<AppSettings> mutate)
    {
        AppSettings copy = Current.Clone();
        mutate(copy);
        Save(copy);
    }

    /// <summary>Temp file plus replace, so a crash mid-write cannot truncate the real file.</summary>
    internal static void WriteAtomic(string path, string contents)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, contents);

        if (File.Exists(path))
        {
            File.Replace(temp, path, null);
        }
        else
        {
            File.Move(temp, path);
        }
    }
}
