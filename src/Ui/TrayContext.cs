using PowerToysGameGuard.Config;
using PowerToysGameGuard.Runner;
using PowerToysGameGuard.Detection;

namespace PowerToysGameGuard.Ui;

/// <summary>Owns the tray icon, the menu and the single settings window.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly SettingsStore _settings;
    private readonly PowerToysController _controller;
    private readonly SuppressionEngine _engine;
    private readonly TrayIcons _icons = new();
    private readonly NotifyIcon _tray;

    private readonly ToolStripMenuItem _enabledItem;
    private readonly ToolStripMenuItem _testModeItem;
    private readonly ToolStripMenuItem _excludeCurrentItem;
    private readonly ToolStripMenuItem _restoreItem;
    private readonly ToolStripMenuItem _statusItem;

    private SettingsForm? _settingsForm;

    public TrayContext(SettingsStore settings, PowerToysController controller)
    {
        _settings = settings;
        _controller = controller;
        _engine = new SuppressionEngine(settings, controller);

        _statusItem = new ToolStripMenuItem("Watching") { Enabled = false };
        _enabledItem = new ToolStripMenuItem("Enabled", null, (_, _) => ToggleEnabled()) { CheckOnClick = false };
        _testModeItem = new ToolStripMenuItem("Detection test mode", null, (_, _) => ToggleTestMode()) { CheckOnClick = false };
        _excludeCurrentItem = new ToolStripMenuItem("Exclude current app", null, (_, _) => ExcludeCurrentApp());
        _restoreItem = new ToolStripMenuItem("Restore PowerToys now", null, (_, _) => _engine.ManualRestore());

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_enabledItem);
        menu.Items.Add(_testModeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_excludeCurrentItem);
        menu.Items.Add(_restoreItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Settings...", null, (_, _) => ShowSettings()));
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitApplication()));
        menu.Opening += (_, _) => RefreshMenu();

        _tray = new NotifyIcon
        {
            Icon = _icons.Watching,
            Text = "PowerToys Game Guard",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowSettings();

        _engine.StatusChanged += OnStatusChanged;
        _engine.Suppressed += OnSuppressed;
        _engine.Restored += OnRestored;
        _engine.Start();
    }

    /// <summary>Restores PowerToys on the way out, whatever the exit path was.</summary>
    public void ShutDown(string reason)
    {
        _engine.Stop();
        _controller.RestoreQuiet(reason);
        _tray.Visible = false;
    }

    private void RefreshMenu()
    {
        AppSettings s = _settings.Current;
        _enabledItem.Checked = s.Enabled;
        _testModeItem.Checked = s.DetectionTestMode;
        _restoreItem.Enabled = _engine.Phase is GuardPhase.Suppressed or GuardPhase.PendingRestore;

        ForegroundApp? app = _engine.Latest?.Foreground;
        _excludeCurrentItem.Enabled = app is not null;
        _excludeCurrentItem.Text = app is null
            ? "Exclude current app"
            : $"Exclude {app.ExeName}";

        _statusItem.Text = _engine.Latest?.ShortText() ?? "Starting...";
    }

    private void ToggleEnabled()
    {
        bool next = !_settings.Current.Enabled;
        _settings.Update(s => s.Enabled = next);
        Log.Info($"Guard {(next ? "enabled" : "disabled")} from the tray menu");
        _engine.Evaluate();
    }

    private void ToggleTestMode()
    {
        bool next = !_settings.Current.DetectionTestMode;
        _settings.Update(s => s.DetectionTestMode = next);
        Log.Info($"Detection test mode {(next ? "on" : "off")}");
        _engine.Evaluate();
    }

    /// <summary>
    /// Adds whatever currently holds the foreground. The menu itself does not steal
    /// focus, so this reads the app you were just using.
    /// </summary>
    private void ExcludeCurrentApp()
    {
        ForegroundApp? app = _engine.Latest?.Foreground;
        if (app is null)
        {
            return;
        }

        _settings.Update(s => s.ExcludedProcesses.Add(app.ExeName));
        Log.Info($"Excluded {app.ExeName} from the tray menu");

        Notify("Exclusion added", $"{app.ExeName} will no longer close PowerToys.");
        _engine.Evaluate();
    }

    private void OnStatusChanged(StatusSnapshot snapshot)
    {
        Icon icon = !snapshot.Enabled
            ? _icons.Disabled
            : snapshot.Phase == GuardPhase.Suppressed
                ? _icons.Suppressed
                : _icons.Watching;

        if (!ReferenceEquals(_tray.Icon, icon))
        {
            _tray.Icon = icon;
        }

        // NotifyIcon.Text is capped at 63 characters by the shell.
        string text = snapshot.ShortText();
        if (_tray.Text != text)
        {
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    private void OnSuppressed(ForegroundApp app) =>
        Notify("PowerToys closed", $"{app.ExeName} went fullscreen. PowerToys will reopen when you leave it.");

    private void OnRestored(string reason) =>
        Notify("PowerToys reopened", reason);

    private void Notify(string title, string message)
    {
        if (!_settings.Current.ShowNotifications)
        {
            return;
        }

        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = message;
        _tray.BalloonTipIcon = ToolTipIcon.Info;
        _tray.ShowBalloonTip(4000);
    }

    public void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(_settings, _engine, _icons.App);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
    }

    public void ExitApplication(string reason = "guard exiting")
    {
        ShutDown(reason);
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settingsForm?.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            _icons.Dispose();
        }

        base.Dispose(disposing);
    }
}
