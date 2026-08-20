using System.Diagnostics;
using PowerToysGameGuard.Native;

namespace PowerToysGameGuard.Detection;

/// <summary>Outcome of one detection pass.</summary>
internal sealed record DetectionResult(
    ForegroundApp? App,
    bool GeometryFullscreen,
    bool ShellFullscreen,
    NativeMethods.UserNotificationState ShellState)
{
    /// <summary>True when either signal says the foreground is fullscreen.</summary>
    public bool IsFullscreen(bool useShellSignal) =>
        App is not null && (GeometryFullscreen || (useShellSignal && ShellFullscreen));
}

/// <summary>
/// Decides whether the foreground window is a fullscreen application and which
/// process owns it.
/// </summary>
internal sealed class FullscreenDetector
{
    /// <summary>
    /// Shell surfaces that legitimately cover the whole monitor and must never be
    /// treated as a fullscreen app.
    /// </summary>
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame",
        "XamlExplorerHostIslandWindow",
        "ForegroundStaging",
    };

    /// <summary>Slack in pixels when comparing the window rect to the monitor rect.</summary>
    private const int Tolerance = 1;

    public DetectionResult Detect()
    {
        NativeMethods.UserNotificationState shellState = NativeMethods.UserNotificationState.AcceptsNotifications;
        bool shellFullscreen = false;

        if (NativeMethods.TryGetUserNotificationState(out var state))
        {
            shellState = state;
            shellFullscreen = state is NativeMethods.UserNotificationState.Busy
                or NativeMethods.UserNotificationState.RunningD3dFullScreen
                or NativeMethods.UserNotificationState.PresentationMode;
        }

        ForegroundApp? app = GetForegroundApp(out bool ignoredShellSurface);

        // No identifiable window means we cannot attribute the shell signal to any
        // process, so we must not act on it.
        if (app is null)
        {
            return new DetectionResult(null, false, false, shellState);
        }

        // A shell surface in the foreground (Start menu, task view, lock screen) also
        // invalidates the process-less shell signal.
        if (ignoredShellSurface)
        {
            return new DetectionResult(app, false, false, shellState);
        }

        return new DetectionResult(app, IsGeometryFullscreen(app), shellFullscreen, shellState);
    }

    /// <summary>
    /// Resolves the foreground window to a process. <paramref name="ignoredShellSurface"/>
    /// is set when the window is a shell surface rather than a real application window.
    /// </summary>
    private static ForegroundApp? GetForegroundApp(out bool ignoredShellSurface)
    {
        ignoredShellSurface = false;

        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == NativeMethods.GetShellWindow() || hwnd == NativeMethods.GetDesktopWindow())
        {
            return null;
        }

        if (!NativeMethods.IsWindowVisible(hwnd))
        {
            return null;
        }

        int style = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_STYLE);
        int exStyle = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE);

        if ((style & NativeMethods.WS_CHILD) != 0 || (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return null;
        }

        string className = NativeMethods.GetClassName(hwnd);
        if (IgnoredClasses.Contains(className))
        {
            ignoredShellSurface = true;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return null;
        }

        string processName;
        try
        {
            using Process p = Process.GetProcessById((int)pid);
            processName = p.ProcessName;
        }
        catch (Exception)
        {
            // Process died between the two calls, or is otherwise unreadable.
            return null;
        }

        return new ForegroundApp(
            hwnd,
            pid,
            processName,
            NativeMethods.TryGetProcessImagePath(pid),
            NativeMethods.GetWindowTitle(hwnd),
            className,
            style);
    }

    /// <summary>
    /// Geometry alone is NOT sufficient, despite the obvious intuition that a maximised
    /// window only fills the work area. Two things break that:
    ///
    ///   - A maximised window overhangs the monitor rect by its border width, so its rect
    ///     is actually larger than the monitor.
    ///   - On a monitor with no taskbar (any secondary monitor under the common "taskbar on
    ///     main display only" setting) the work area IS the monitor rect.
    ///
    /// Together those make an ordinary maximised window indistinguishable from fullscreen
    /// by geometry. The caption is the reliable discriminator: fullscreen and
    /// borderless-fullscreen windows have none, ordinary framed windows do. Deliberately
    /// not keying on WS_MAXIMIZE, because plenty of games implement borderless fullscreen
    /// by maximising a caption-less window.
    /// </summary>
    private static bool IsGeometryFullscreen(ForegroundApp app)
    {
        if (app.HasCaption)
        {
            return false;
        }

        IntPtr hwnd = app.Hwnd;

        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT window))
        {
            return false;
        }

        if (window.Width <= 0 || window.Height <= 0)
        {
            return false;
        }

        if (!NativeMethods.TryGetMonitorRect(hwnd, out NativeMethods.RECT monitor))
        {
            return false;
        }

        return window.Left <= monitor.Left + Tolerance
            && window.Top <= monitor.Top + Tolerance
            && window.Right >= monitor.Right - Tolerance
            && window.Bottom >= monitor.Bottom - Tolerance;
    }
}
