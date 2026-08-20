using PowerToysGameGuard.Config;
using PowerToysGameGuard.Runner;
using PowerToysGameGuard.Native;

namespace PowerToysGameGuard.Detection;

internal enum GuardPhase
{
    Normal,
    PendingSuppress,
    Suppressed,
    PendingRestore,
}

/// <summary>What the tray tooltip and the settings status line render.</summary>
internal sealed record StatusSnapshot(
    GuardPhase Phase,
    ForegroundApp? Foreground,
    bool IsFullscreen,
    bool IsExcluded,
    bool ShellFullscreen,
    TimeSpan PendingFor,
    bool Enabled,
    bool TestMode,
    bool ManualHold)
{
    /// <summary>One-line human readable state, used verbatim in the settings window.</summary>
    public string Describe()
    {
        if (!Enabled)
        {
            return "Guard disabled";
        }

        string who = Foreground is null
            ? "Foreground: (none)"
            : $"Foreground: {Foreground.ExeName}";

        // Naming the reason matters: "maximised" is the case people expect to trigger
        // and it deliberately does not.
        string fs = IsFullscreen
            ? "fullscreen"
            : Foreground is { IsMaximised: true } ? "maximised, not fullscreen"
            : Foreground is { HasCaption: true } ? "windowed"
            : "not fullscreen";
        string ex = IsExcluded ? "excluded" : "not excluded";

        string phase = Phase switch
        {
            GuardPhase.PendingSuppress => $"suppressing in {Math.Max(0, PendingFor.TotalSeconds):0.0}s",
            GuardPhase.Suppressed => TestMode ? "SUPPRESSED (test mode, PowerToys untouched)" : "SUPPRESSED",
            GuardPhase.PendingRestore => $"restoring in {Math.Max(0, PendingFor.TotalSeconds):0.0}s",
            _ => ManualHold ? "watching (manual hold)" : "watching",
        };

        return $"{who} | {fs} | {ex} | {phase}";
    }

    /// <summary>Short form for the tray tooltip, which Windows truncates at 63 chars.</summary>
    public string ShortText()
    {
        if (!Enabled)
        {
            return "PowerToys Game Guard: disabled";
        }

        return Phase switch
        {
            GuardPhase.Suppressed => $"PowerToys off ({Truncate(Foreground?.ExeName ?? "fullscreen app", 24)})",
            GuardPhase.PendingSuppress => "PowerToys Game Guard: fullscreen detected",
            GuardPhase.PendingRestore => "PowerToys Game Guard: restoring",
            _ => "PowerToys Game Guard: watching",
        };
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}

/// <summary>
/// The state machine: Normal -> PendingSuppress -> Suppressed -> PendingRestore -> Normal.
///
/// Driven by a WinForms timer plus an EVENT_SYSTEM_FOREGROUND hook for instant reaction
/// on alt-tab. The hook only requests an evaluation; all logic stays on the UI thread.
/// </summary>
internal sealed class SuppressionEngine : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly PowerToysController _controller;
    private readonly FullscreenDetector _detector = new();
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly SynchronizationContext _uiContext;

    // Held in a field so the GC cannot collect the delegate the hook still points at.
    private readonly NativeMethods.WinEventProc _winEventProc;
    private IntPtr _winEventHook = IntPtr.Zero;

    private GuardPhase _phase = GuardPhase.Normal;
    private DateTime _phaseSince = DateTime.UtcNow;
    private DateTime _suppressedAt = DateTime.UtcNow;
    private uint _candidatePid;

    /// <summary>
    /// Set by "Restore PowerToys now". Blocks re-suppression until the foreground stops
    /// qualifying at least once, so the manual override is not undone a tick later.
    /// </summary>
    private bool _manualHold;

    /// <summary>
    /// Last time the foreground qualified for suppression. Used to ride out single
    /// non-qualifying samples: a tooltip, a menu or a splash window can steal the
    /// foreground for one tick, and without this the countdown restarts every time.
    /// </summary>
    private DateTime _lastQualifyingUtc = DateTime.MinValue;

    /// <summary>How long a non-qualifying foreground must persist before it counts.</summary>
    private const int DisqualifyGraceMs = 1000;

    private bool _disposed;

    public SuppressionEngine(SettingsStore settings, PowerToysController controller)
    {
        _settings = settings;
        _controller = controller;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();

        _timer.Interval = settings.Current.PollIntervalMs;
        _timer.Tick += (_, _) => Evaluate();

        _winEventProc = OnWinEvent;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>Fired on every evaluation so the UI can render live status.</summary>
    public event Action<StatusSnapshot>? StatusChanged;

    public GuardPhase Phase => _phase;

    public StatusSnapshot? Latest { get; private set; }

    public void Start()
    {
        _winEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventProc,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        if (_winEventHook == IntPtr.Zero)
        {
            Log.Warn("SetWinEventHook failed, falling back to polling only");
        }

        _timer.Start();
        Evaluate();
        Log.Info($"Engine started (poll {_timer.Interval}ms)");
    }

    public void Stop()
    {
        _timer.Stop();

        if (_winEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
    }

    /// <summary>Clears the manual hold and restores immediately.</summary>
    public void ManualRestore()
    {
        _manualHold = true;

        if (_phase is GuardPhase.Suppressed or GuardPhase.PendingRestore)
        {
            DoRestore("manual restore from tray");
        }

        TransitionTo(GuardPhase.Normal);
        Evaluate();
    }

    private void OnSettingsChanged()
    {
        int interval = _settings.Current.PollIntervalMs;
        if (_timer.Interval != interval)
        {
            _timer.Interval = interval;
        }
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Hook callbacks arrive on our message loop, but marshal defensively so a
        // future hook flag change cannot put engine state on another thread.
        _uiContext.Post(_ => Evaluate(), null);
    }

    /// <summary>One pass of the state machine. Safe to call as often as you like.</summary>
    public void Evaluate()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            EvaluateCore();
        }
        catch (Exception ex)
        {
            Log.Error("Evaluation failed", ex);
        }
    }

    private void EvaluateCore()
    {
        AppSettings settings = _settings.Current;
        DetectionResult detection = _detector.Detect();

        bool fullscreen = detection.IsFullscreen(settings.UseShellNotificationState);
        bool excluded = detection.App is not null && settings.IsExcluded(detection.App.ProcessName);
        bool rawQualifies = fullscreen && !excluded;

        // Release the manual hold as soon as the triggering app stops qualifying.
        if (_manualHold && !rawQualifies)
        {
            _manualHold = false;
        }

        bool qualifies = rawQualifies && !_manualHold;

        if (!settings.Enabled)
        {
            if (_phase != GuardPhase.Normal)
            {
                DoRestore("guard disabled");
                TransitionTo(GuardPhase.Normal);
            }

            Publish(detection, fullscreen, excluded, settings);
            return;
        }

        DateTime now = DateTime.UtcNow;

        if (qualifies)
        {
            _lastQualifyingUtc = now;
        }

        // A blip shorter than the grace is ignored, so a transient foreground steal
        // neither restarts the countdown nor bounces us out of suppression.
        bool settledNotQualifying = !qualifies
            && (now - _lastQualifyingUtc).TotalMilliseconds >= DisqualifyGraceMs;

        switch (_phase)
        {
            case GuardPhase.Normal:
                if (qualifies)
                {
                    _candidatePid = detection.App!.ProcessId;
                    TransitionTo(GuardPhase.PendingSuppress);
                    Log.Info($"Fullscreen candidate: {detection.App.ExeName} (pid {_candidatePid}), waiting {settings.EnterDelayMs}ms");
                }

                break;

            case GuardPhase.PendingSuppress:
                if (settledNotQualifying)
                {
                    TransitionTo(GuardPhase.Normal);
                }
                else if (!qualifies)
                {
                    // Within the grace: hold the countdown rather than restarting it.
                }
                else if (detection.App!.ProcessId != _candidatePid)
                {
                    // A different app took over: restart the timer against the new one.
                    _candidatePid = detection.App.ProcessId;
                    _phaseSince = now;
                }
                else if ((now - _phaseSince).TotalMilliseconds >= settings.EnterDelayMs)
                {
                    DoSuppress(detection.App, settings);
                }

                break;

            case GuardPhase.Suppressed:
                if (settledNotQualifying)
                {
                    TransitionTo(GuardPhase.PendingRestore);
                }
                else
                {
                    EnforceMaxDuration(settings, now);
                }

                break;

            case GuardPhase.PendingRestore:
                if (qualifies)
                {
                    // Brief alt-tab or a resolution change: never left the game.
                    TransitionTo(GuardPhase.Suppressed);
                }
                else if ((now - _phaseSince).TotalMilliseconds >= settings.ExitDelayMs)
                {
                    DoRestore("fullscreen ended");
                    TransitionTo(GuardPhase.Normal);
                }
                else
                {
                    EnforceMaxDuration(settings, now);
                }

                break;
        }

        Publish(detection, fullscreen, excluded, settings);
    }

    private void DoSuppress(ForegroundApp app, AppSettings settings)
    {
        if (settings.DetectionTestMode)
        {
            Log.Info($"[TEST MODE] Would suppress PowerToys for {app.ExeName}");
        }
        else
        {
            _controller.Suppress(app.ExeName);
            Suppressed?.Invoke(app);
        }

        _suppressedAt = DateTime.UtcNow;
        TransitionTo(GuardPhase.Suppressed);
    }

    private void DoRestore(string reason)
    {
        if (_settings.Current.DetectionTestMode)
        {
            Log.Info($"[TEST MODE] Would restore PowerToys ({reason})");
            return;
        }

        if (_controller.Restore(reason))
        {
            Restored?.Invoke(reason);
        }
    }

    /// <summary>
    /// Safety net for the case where detection gets stuck on a window that never stops
    /// reporting fullscreen. Restores and holds so it does not immediately re-fire.
    /// </summary>
    private void EnforceMaxDuration(AppSettings settings, DateTime now)
    {
        if (settings.MaxSuppressionMinutes <= 0)
        {
            return;
        }

        if ((now - _suppressedAt).TotalMinutes < settings.MaxSuppressionMinutes)
        {
            return;
        }

        Log.Warn($"Max suppression of {settings.MaxSuppressionMinutes} min reached, forcing a restore");
        DoRestore("max suppression duration reached");
        _manualHold = true;
        TransitionTo(GuardPhase.Normal);
    }

    private void TransitionTo(GuardPhase phase)
    {
        if (_phase == phase)
        {
            return;
        }

        Log.Info($"{_phase} -> {phase}");
        _phase = phase;
        _phaseSince = DateTime.UtcNow;
    }

    private void Publish(DetectionResult detection, bool fullscreen, bool excluded, AppSettings settings)
    {
        TimeSpan pending = _phase switch
        {
            GuardPhase.PendingSuppress =>
                TimeSpan.FromMilliseconds(settings.EnterDelayMs) - (DateTime.UtcNow - _phaseSince),
            GuardPhase.PendingRestore =>
                TimeSpan.FromMilliseconds(settings.ExitDelayMs) - (DateTime.UtcNow - _phaseSince),
            _ => TimeSpan.Zero,
        };

        var snapshot = new StatusSnapshot(
            _phase,
            detection.App,
            fullscreen,
            excluded,
            detection.ShellFullscreen,
            pending,
            settings.Enabled,
            settings.DetectionTestMode,
            _manualHold);

        Latest = snapshot;
        StatusChanged?.Invoke(snapshot);
    }

    /// <summary>Raised after PowerToys was actually taken down, for the balloon tip.</summary>
    public event Action<ForegroundApp>? Suppressed;

    /// <summary>Raised after PowerToys was actually relaunched.</summary>
    public event Action<string>? Restored;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        Stop();
        _timer.Dispose();
    }
}
