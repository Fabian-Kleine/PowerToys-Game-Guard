using System.Diagnostics;
using PowerToysGameGuard.Native;

namespace PowerToysGameGuard.Ui;

/// <summary>
/// Picks a running application by its visible top-level window. Good for anything you
/// can alt-tab to; exclusive-fullscreen games need the capture button on the settings
/// form instead.
/// </summary>
internal sealed class ProcessPickerForm : Form
{
    private readonly ListView _list;

    public ProcessPickerForm()
    {
        Text = "Add from running apps";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(560, 420);
        MinimumSize = new Size(420, 300);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = true,
            HideSelection = false,
        };
        _list.Columns.Add("Process", 190);
        _list.Columns.Add("Window", 330);
        _list.DoubleClick += (_, _) => Accept();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8),
            AutoSize = true,
        };

        var ok = new Button { Text = "Add", DialogResult = DialogResult.None, AutoSize = true };
        ok.Click += (_, _) => Accept();

        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };

        var refresh = new Button { Text = "Refresh", AutoSize = true };
        refresh.Click += (_, _) => Populate();

        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(refresh);

        Controls.Add(_list);
        Controls.Add(buttons);

        AcceptButton = ok;
        CancelButton = cancel;

        Populate();
    }

    /// <summary>Process names the user picked, with the .exe suffix.</summary>
    public List<string> SelectedProcessNames { get; } = new();

    private void Accept()
    {
        SelectedProcessNames.Clear();

        foreach (ListViewItem item in _list.SelectedItems)
        {
            SelectedProcessNames.Add(item.Text);
        }

        if (SelectedProcessNames.Count == 0)
        {
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    private void Populate()
    {
        _list.BeginUpdate();
        _list.Items.Clear();

        foreach ((string exe, string title) in EnumerateWindowedApps())
        {
            _list.Items.Add(new ListViewItem(new[] { exe, title }));
        }

        _list.EndUpdate();
    }

    /// <summary>One row per process that owns at least one visible, titled top-level window.</summary>
    private static IEnumerable<(string Exe, string Title)> EnumerateWindowedApps()
    {
        var byProcess = new Dictionary<uint, string>();

        NativeMethods.EnumWindows(
            (hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd))
                {
                    return true;
                }

                int exStyle = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE);
                if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                {
                    return true;
                }

                string title = NativeMethods.GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                {
                    return true;
                }

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0 && !byProcess.ContainsKey(pid))
                {
                    byProcess[pid] = title;
                }

                return true;
            },
            IntPtr.Zero);

        var rows = new List<(string, string)>();

        foreach ((uint pid, string title) in byProcess)
        {
            try
            {
                using Process p = Process.GetProcessById((int)pid);
                rows.Add(($"{p.ProcessName}.exe", title));
            }
            catch (Exception)
            {
                // Process exited while we were enumerating.
            }
        }

        return rows
            .DistinctBy(r => r.Item1, StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r.Item1, StringComparer.OrdinalIgnoreCase);
    }
}
