using System.Text.Json;

namespace PowerToysGameGuard.Config;

/// <summary>
/// The crash-safety record. Written before PowerToys is killed and cleared after it
/// is relaunched, so a guard crash or a hard reboot cannot leave PowerToys dead.
/// </summary>
internal sealed class GuardState
{
    public bool Suppressed { get; set; }

    public string? RunnerPath { get; set; }

    public DateTime SinceUtc { get; set; }

    public string? TriggerProcess { get; set; }
}

internal sealed class StateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public GuardState? Read()
    {
        try
        {
            if (!File.Exists(AppPaths.StateFile))
            {
                return null;
            }

            return JsonSerializer.Deserialize<GuardState>(File.ReadAllText(AppPaths.StateFile), Options);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to read state file", ex);
            return null;
        }
    }

    public void Write(GuardState state)
    {
        try
        {
            AppPaths.EnsureDataDirectory();
            SettingsStore.WriteAtomic(AppPaths.StateFile, JsonSerializer.Serialize(state, Options));
        }
        catch (Exception ex)
        {
            Log.Error("Failed to write state file", ex);
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(AppPaths.StateFile))
            {
                File.Delete(AppPaths.StateFile);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to clear state file", ex);
        }
    }
}
