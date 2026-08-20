using System.Text.Json.Serialization;

namespace PowerToysGameGuard.Config;

/// <summary>
/// User settings, persisted as %LOCALAPPDATA%\PowerToysGameGuard\settings.json.
/// Every property has a usable default so the file stays hand-editable and
/// forward compatible.
/// </summary>
internal sealed class AppSettings
{
    /// <summary>Master switch. When false the guard watches nothing and touches nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Detect, log and show status, but never kill or relaunch PowerToys.</summary>
    public bool DetectionTestMode { get; set; }

    /// <summary>
    /// Process names that must never trigger suppression. Matched case-insensitively,
    /// with or without the .exe suffix.
    /// </summary>
    public List<string> ExcludedProcesses { get; set; } = new(DefaultExclusions);

    /// <summary>How long a fullscreen app must hold the foreground before we act.</summary>
    public int EnterDelayMs { get; set; } = 3000;

    /// <summary>How long the foreground must be non-fullscreen before we restore.</summary>
    public int ExitDelayMs { get; set; } = 5000;

    public int PollIntervalMs { get; set; } = 500;

    /// <summary>Also treat SHQueryUserNotificationState as a fullscreen signal.</summary>
    public bool UseShellNotificationState { get; set; } = true;

    /// <summary>Cached path to PowerToys.exe so we can relaunch it after it is dead.</summary>
    public string? RunnerPath { get; set; }

    /// <summary>Force a restore after this long. 0 disables the safety net.</summary>
    public int MaxSuppressionMinutes { get; set; } = 360;

    public bool ShowNotifications { get; set; } = true;

    /// <summary>
    /// The shell entries are mandatory in practice: the lock screen and the Start menu
    /// are both fullscreen by the geometry test and would otherwise trip suppression.
    /// The browsers and players are there so fullscreen video does not kill PowerToys.
    /// </summary>
    [JsonIgnore]
    internal static IReadOnlyList<string> DefaultExclusions { get; } = new[]
    {
        "explorer.exe",
        "LockApp.exe",
        "SearchHost.exe",
        "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe",
        "ApplicationFrameHost.exe",
        "TextInputHost.exe",
        "chrome.exe",
        "msedge.exe",
        "firefox.exe",
        "vlc.exe",
        "mpv.exe",
        "mpc-hc64.exe",
    };

    /// <summary>Normalises to a lower-case name with the .exe suffix stripped.</summary>
    internal static string NormaliseProcessName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.ToLowerInvariant();
    }

    internal bool IsExcluded(string processName)
    {
        string target = NormaliseProcessName(processName);
        return ExcludedProcesses.Any(e => string.Equals(NormaliseProcessName(e), target, StringComparison.Ordinal));
    }

    internal AppSettings Clone() => new()
    {
        Enabled = Enabled,
        DetectionTestMode = DetectionTestMode,
        ExcludedProcesses = new List<string>(ExcludedProcesses),
        EnterDelayMs = EnterDelayMs,
        ExitDelayMs = ExitDelayMs,
        PollIntervalMs = PollIntervalMs,
        UseShellNotificationState = UseShellNotificationState,
        RunnerPath = RunnerPath,
        MaxSuppressionMinutes = MaxSuppressionMinutes,
        ShowNotifications = ShowNotifications,
    };

    /// <summary>Clamps anything a hand edit could have made nonsensical.</summary>
    internal void Sanitise()
    {
        EnterDelayMs = Math.Clamp(EnterDelayMs, 0, 120_000);
        ExitDelayMs = Math.Clamp(ExitDelayMs, 0, 120_000);
        PollIntervalMs = Math.Clamp(PollIntervalMs, 100, 10_000);
        MaxSuppressionMinutes = Math.Clamp(MaxSuppressionMinutes, 0, 10_080);

        ExcludedProcesses = ExcludedProcesses
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim())
            .DistinctBy(NormaliseProcessName, StringComparer.Ordinal)
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
