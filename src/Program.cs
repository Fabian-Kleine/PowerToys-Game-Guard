using Microsoft.Win32;
using PowerToysGameGuard.Config;
using PowerToysGameGuard.Runner;
using PowerToysGameGuard.Setup;
using PowerToysGameGuard.Ui;

namespace PowerToysGameGuard;

internal static class Program
{
    private const string MutexName = @"Local\PowerToysGameGuard.SingleInstance";

    private static TrayContext? _context;
    private static PowerToysController? _controller;

    [STAThread]
    private static void Main(string[] args)
    {
        // The published exe doubles as installer and updater. Runs before the mutex,
        // because the installed guard it replaces is the one holding it.
        if (Installer.TryHandle(args))
        {
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // A second copy from autostart plus a manual launch is normal, not an error.
            // A manual one (Start menu) should still show something, so ask the running
            // guard to open its settings.
            if (!args.Contains("--tray", StringComparer.OrdinalIgnoreCase))
            {
                InstanceSignals.Signal(InstanceSignals.ShowSettingsEventName);
            }

            return;
        }

        ApplicationConfiguration.Initialize();
        Log.Init();

        // Autostart passes --tray. Anything else is a manual launch, and on the very
        // first one there is nothing to see but a tray icon, which reads as "broken".
        bool fromAutostart = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        bool firstRun = !File.Exists(AppPaths.SettingsFile);

        var settings = new SettingsStore();
        settings.Load();

        var state = new StateStore();
        _controller = new PowerToysController(settings, state);

        // Crash safety, first thing: if a previous run left PowerToys down, bring it
        // back before doing anything else. The engine re-suppresses within the enter
        // delay if a game really is still running.
        _controller.RestoreOnStartup();

        HookShutdownPaths();

        _context = new TrayContext(settings, _controller);

        // Setup asks a running guard to quit before replacing its exe; exiting through the
        // tray path keeps the PowerToys restore attached.
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        using IDisposable quitListener = InstanceSignals.Listen(
            InstanceSignals.QuitEventName, ui, () => _context.ExitApplication("setup requested exit"));
        using IDisposable showListener = InstanceSignals.Listen(
            InstanceSignals.ShowSettingsEventName, ui, () => _context.ShowSettings());

        if (args.Contains("--settings", StringComparer.OrdinalIgnoreCase) || (firstRun && !fromAutostart))
        {
            _context.ShowSettings();
        }

        Application.Run(_context);
    }

    /// <summary>
    /// Every way this process can end must relaunch PowerToys. A missed restore is the
    /// failure mode that actually hurts: PowerToys stays dead until the user notices.
    /// </summary>
    private static void HookShutdownPaths()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            _controller?.RestoreQuiet("process exit");

        SystemEvents.SessionEnding += (_, e) =>
        {
            Log.Info($"Session ending ({e.Reason})");
            _context?.ShutDown("session ending");
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception", e.ExceptionObject as Exception);
            _controller?.RestoreQuiet("unhandled exception");
        };

        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
        };

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
    }
}
