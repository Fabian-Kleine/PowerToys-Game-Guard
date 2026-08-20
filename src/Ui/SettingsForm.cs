using PowerToysGameGuard.Config;
using PowerToysGameGuard.Runner;
using PowerToysGameGuard.Detection;

namespace PowerToysGameGuard.Ui;

/// <summary>
/// The settings window. Every change applies and saves immediately, so there is no
/// OK/Cancel to get wrong. The live status line at the bottom is the tuning tool:
/// combined with test mode it lets the exclusion list be built before anything is killed.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly SettingsStore _settings;
    private readonly SuppressionEngine _engine;

    private readonly CheckBox _enabled = new() { Text = "Guard enabled", AutoSize = true };
    private readonly CheckBox _testMode = new() { Text = "Detection test mode (never touch PowerToys)", AutoSize = true };
    private readonly CheckBox _autostart = new() { Text = "Start with Windows", AutoSize = true };
    private readonly CheckBox _notifications = new() { Text = "Show tray notifications", AutoSize = true };
    private readonly CheckBox _shellSignal = new() { Text = "Also use the Windows fullscreen/presentation state signal", AutoSize = true };

    private readonly ListBox _exclusions = new() { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false };
    private readonly Button _captureButton = new() { Text = "Capture in 5 seconds...", Width = 170 };

    private readonly NumericUpDown _enterDelay = new() { Minimum = 0, Maximum = 120, Width = 70 };
    private readonly NumericUpDown _exitDelay = new() { Minimum = 0, Maximum = 120, Width = 70 };
    private readonly NumericUpDown _maxSuppression = new() { Minimum = 0, Maximum = 10080, Width = 70 };

    private readonly TextBox _runnerPath = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };

    private readonly System.Windows.Forms.Timer _captureTimer = new() { Interval = 1000 };
    private int _captureRemaining;

    /// <summary>Suppresses save-on-change while the form is being populated.</summary>
    private bool _loading;

    public SettingsForm(SettingsStore settings, SuppressionEngine engine, Icon icon)
    {
        _settings = settings;
        _engine = engine;

        Text = "PowerToys Game Guard";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(660, 620);
        MinimumSize = new Size(560, 560);
        ShowInTaskbar = true;

        Controls.Add(BuildLayout());

        _captureTimer.Tick += OnCaptureTick;
        _engine.StatusChanged += OnStatusChanged;

        LoadFromSettings();

        if (_engine.Latest is { } latest)
        {
            _status.Text = latest.Describe();
        }
    }

    private Control BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(10),
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildOptionsGroup(), 0, 0);
        root.Controls.Add(BuildExclusionsGroup(), 0, 1);
        root.Controls.Add(BuildTuningGroup(), 0, 2);
        root.Controls.Add(BuildStatusGroup(), 0, 3);
        root.Controls.Add(BuildButtonRow(), 0, 4);

        return root;
    }

    private Control BuildOptionsGroup()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 10),
            WrapContents = false,
        };

        _enabled.CheckedChanged += (_, _) => SaveFromControls();
        _testMode.CheckedChanged += (_, _) => SaveFromControls();
        _notifications.CheckedChanged += (_, _) => SaveFromControls();
        _shellSignal.CheckedChanged += (_, _) => SaveFromControls();
        _autostart.CheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                Autostart.SetEnabled(_autostart.Checked);
            }
        };

        flow.Controls.Add(_enabled);
        flow.Controls.Add(_testMode);
        flow.Controls.Add(_shellSignal);
        flow.Controls.Add(_notifications);
        flow.Controls.Add(_autostart);

        return new GroupBox
        {
            Text = "Behaviour",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Controls = { flow },
        };
    }

    private Control BuildExclusionsGroup()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(10, 6, 10, 10),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(8, 0, 0, 0),
        };

        var fromRunning = new Button { Text = "Add from running apps...", Width = 170 };
        fromRunning.Click += (_, _) => AddFromRunningApps();

        var manual = new Button { Text = "Add manually...", Width = 170 };
        manual.Click += (_, _) => AddManually();

        _captureButton.Click += (_, _) => StartCapture();

        var remove = new Button { Text = "Remove", Width = 170 };
        remove.Click += (_, _) => RemoveSelected();

        var reset = new Button { Text = "Restore defaults", Width = 170 };
        reset.Click += (_, _) => ResetExclusions();

        buttons.Controls.Add(fromRunning);
        buttons.Controls.Add(manual);
        buttons.Controls.Add(_captureButton);
        buttons.Controls.Add(remove);
        buttons.Controls.Add(reset);

        layout.Controls.Add(_exclusions, 0, 0);
        layout.Controls.Add(buttons, 1, 0);

        return new GroupBox
        {
            Text = "Excluded applications (these never trigger suppression)",
            Dock = DockStyle.Fill,
            Controls = { layout },
        };
    }

    private Control BuildTuningGroup()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 10),
        };

        _enterDelay.ValueChanged += (_, _) => SaveFromControls();
        _exitDelay.ValueChanged += (_, _) => SaveFromControls();
        _maxSuppression.ValueChanged += (_, _) => SaveFromControls();

        layout.Controls.Add(new Label { Text = "Wait before closing (s):", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) }, 0, 0);
        layout.Controls.Add(_enterDelay, 1, 0);
        layout.Controls.Add(new Label { Text = "Wait before reopening (s):", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(16, 8, 3, 3) }, 2, 0);
        layout.Controls.Add(_exitDelay, 3, 0);

        layout.Controls.Add(new Label { Text = "Force reopen after (min, 0 = off):", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) }, 0, 1);
        layout.Controls.Add(_maxSuppression, 1, 1);

        var browse = new Button { Text = "Browse...", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
        browse.Click += (_, _) => BrowseForRunner();

        var pathRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 6, 0, 0),
        };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.Controls.Add(_runnerPath, 0, 0);
        pathRow.Controls.Add(browse, 1, 0);

        layout.Controls.Add(new Label { Text = "PowerToys.exe:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 12, 3, 3) }, 0, 2);
        layout.Controls.Add(pathRow, 1, 2);
        layout.SetColumnSpan(pathRow, 3);

        return new GroupBox
        {
            Text = "Timing and target",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Controls = { layout },
        };
    }

    private Control BuildStatusGroup()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 4, 10, 8),
        };
        panel.Controls.Add(_status);

        // Fixed height on purpose: an auto-sized GroupBox around a Dock=Fill label
        // collapses to zero, which hides the one control used to tune detection.
        return new GroupBox
        {
            Text = "Live status",
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = 58,
            Controls = { panel },
        };
    }

    private Control BuildButtonRow()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 8, 0, 0),
        };

        var close = new Button { Text = "Close", AutoSize = true };
        close.Click += (_, _) => Close();

        var openLog = new Button { Text = "Open log", AutoSize = true };
        openLog.Click += (_, _) => OpenLog();

        flow.Controls.Add(close);
        flow.Controls.Add(openLog);

        AcceptButton = close;
        return flow;
    }

    // ---- load / save -------------------------------------------------------

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            AppSettings s = _settings.Current;

            _enabled.Checked = s.Enabled;
            _testMode.Checked = s.DetectionTestMode;
            _notifications.Checked = s.ShowNotifications;
            _shellSignal.Checked = s.UseShellNotificationState;
            _autostart.Checked = Autostart.IsEnabled();

            _enterDelay.Value = Math.Clamp(s.EnterDelayMs / 1000m, _enterDelay.Minimum, _enterDelay.Maximum);
            _exitDelay.Value = Math.Clamp(s.ExitDelayMs / 1000m, _exitDelay.Minimum, _exitDelay.Maximum);
            _maxSuppression.Value = Math.Clamp(s.MaxSuppressionMinutes, _maxSuppression.Minimum, _maxSuppression.Maximum);

            _runnerPath.Text = s.RunnerPath
                ?? PowerToysLocator.Discover(null)
                ?? "(not found)";

            RefreshExclusionList(s);
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshExclusionList(AppSettings s)
    {
        _exclusions.BeginUpdate();
        _exclusions.Items.Clear();
        foreach (string entry in s.ExcludedProcesses)
        {
            _exclusions.Items.Add(entry);
        }

        _exclusions.EndUpdate();
    }

    private void SaveFromControls()
    {
        if (_loading)
        {
            return;
        }

        AppSettings s = _settings.Current.Clone();
        s.Enabled = _enabled.Checked;
        s.DetectionTestMode = _testMode.Checked;
        s.ShowNotifications = _notifications.Checked;
        s.UseShellNotificationState = _shellSignal.Checked;
        s.EnterDelayMs = (int)(_enterDelay.Value * 1000);
        s.ExitDelayMs = (int)(_exitDelay.Value * 1000);
        s.MaxSuppressionMinutes = (int)_maxSuppression.Value;

        _settings.Save(s);
        _engine.Evaluate();
    }

    private void SaveExclusions(IEnumerable<string> entries)
    {
        AppSettings s = _settings.Current.Clone();
        s.ExcludedProcesses = entries.ToList();
        _settings.Save(s);

        _loading = true;
        try
        {
            RefreshExclusionList(_settings.Current);
        }
        finally
        {
            _loading = false;
        }

        _engine.Evaluate();
    }

    // ---- exclusion editing -------------------------------------------------

    private void AddExclusions(IEnumerable<string> names)
    {
        List<string> merged = _settings.Current.ExcludedProcesses.ToList();
        merged.AddRange(names);

        // Sanitise() in the store handles trimming, de-duplication and sorting.
        SaveExclusions(merged);
    }

    private void AddFromRunningApps()
    {
        using var picker = new ProcessPickerForm();
        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            AddExclusions(picker.SelectedProcessNames);
        }
    }

    private void AddManually()
    {
        using var dialog = new TextPromptForm(
            "Add exclusion",
            "Process name, for example: notepad.exe",
            Icon!);

        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.Value))
        {
            AddExclusions(new[] { dialog.Value.Trim() });
        }
    }

    private void RemoveSelected()
    {
        var doomed = _exclusions.SelectedItems.Cast<object>().Select(o => o.ToString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (doomed.Count == 0)
        {
            return;
        }

        SaveExclusions(_settings.Current.ExcludedProcesses.Where(e => !doomed.Contains(e)));
    }

    private void ResetExclusions()
    {
        DialogResult answer = MessageBox.Show(
            this,
            "Replace the exclusion list with the defaults?",
            "Restore defaults",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (answer == DialogResult.Yes)
        {
            SaveExclusions(AppSettings.DefaultExclusions);
        }
    }

    // ---- capture -----------------------------------------------------------

    /// <summary>
    /// Counts down, then records whatever holds the foreground. This is the only
    /// practical way to add an exclusive-fullscreen game, which cannot be alt-tabbed
    /// away from without leaving fullscreen.
    /// </summary>
    private void StartCapture()
    {
        if (_captureTimer.Enabled)
        {
            CancelCapture();
            return;
        }

        _captureRemaining = 5;
        _captureButton.Text = $"Switch to the app... {_captureRemaining}";
        _captureTimer.Start();
    }

    private void OnCaptureTick(object? sender, EventArgs e)
    {
        _captureRemaining--;

        if (_captureRemaining > 0)
        {
            _captureButton.Text = $"Switch to the app... {_captureRemaining}";
            return;
        }

        CancelCapture();

        ForegroundApp? app = new FullscreenDetector().Detect().App;
        if (app is null)
        {
            MessageBox.Show(this, "Could not identify the foreground application.", "Capture", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.Equals(app.ProcessName, "PowerToysGameGuard", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "That captured this window. Try again and switch to the game first.", "Capture", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        AddExclusions(new[] { app.ExeName });
        Log.Info($"Captured exclusion: {app.ExeName}");
    }

    private void CancelCapture()
    {
        _captureTimer.Stop();
        _captureButton.Text = "Capture in 5 seconds...";
    }

    // ---- misc --------------------------------------------------------------

    private void BrowseForRunner()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Locate PowerToys.exe",
            Filter = "PowerToys runner|PowerToys.exe|Executables|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings.Update(s => s.RunnerPath = dialog.FileName);
        _runnerPath.Text = dialog.FileName;
    }

    private static void OpenLog()
    {
        try
        {
            AppPaths.EnsureDataDirectory();
            if (!File.Exists(AppPaths.LogFile))
            {
                File.WriteAllText(AppPaths.LogFile, string.Empty);
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Failed to open the log", ex);
        }
    }

    private void OnStatusChanged(StatusSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => _status.Text = snapshot.Describe());
            return;
        }

        _status.Text = snapshot.Describe();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _engine.StatusChanged -= OnStatusChanged;
        _captureTimer.Stop();
        _captureTimer.Dispose();
        base.OnFormClosed(e);
    }
}

/// <summary>Minimal one-line input dialog, since WinForms has no built-in prompt.</summary>
internal sealed class TextPromptForm : Form
{
    private readonly TextBox _input = new() { Dock = DockStyle.Fill };

    public TextPromptForm(string title, string prompt, Icon icon)
    {
        Text = title;
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(400, 120);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        layout.Controls.Add(new Label { Text = prompt, AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        layout.Controls.Add(_input, 0, 1);
        layout.Controls.Add(buttons, 0, 2);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public string Value => _input.Text;
}
