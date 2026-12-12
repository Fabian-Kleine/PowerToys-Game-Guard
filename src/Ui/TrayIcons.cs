using System.Drawing.Drawing2D;
using PowerToysGameGuard.Native;

namespace PowerToysGameGuard.Ui;

/// <summary>
/// Tray icons drawn at runtime: colour carries the state, green watching, orange suppressed,
/// grey disabled. <see cref="App"/> is the app icon (Assets/app.ico) for windows.
/// </summary>
internal sealed class TrayIcons : IDisposable
{
    private readonly List<IntPtr> _handles = new();

    public TrayIcons()
    {
        Watching = Build(Color.FromArgb(46, 160, 67), Glyph.Dot);
        Suppressed = Build(Color.FromArgb(219, 109, 40), Glyph.Bar);
        Disabled = Build(Color.FromArgb(120, 124, 130), Glyph.None);
        App = LoadApp();
    }

    private enum Glyph
    {
        None,
        Dot,
        Bar,
    }

    public Icon Watching { get; }

    public Icon Suppressed { get; }

    public Icon Disabled { get; }

    /// <summary>The app icon, the same one the exe carries, for the title bar of its windows.</summary>
    public Icon App { get; }

    private static Icon LoadApp()
    {
        using Stream? stream = typeof(TrayIcons).Assembly.GetManifestResourceStream("PowerToysGameGuard.app.ico");
        return stream is null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream);
    }

    private Icon Build(Color fill, Glyph glyph)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size);

        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var body = new Rectangle(2, 2, size - 5, size - 5);
            using (var brush = new SolidBrush(fill))
            {
                g.FillEllipse(brush, body);
            }

            using (var pen = new Pen(Color.FromArgb(210, 255, 255, 255), 2f))
            {
                g.DrawEllipse(pen, body);
            }

            switch (glyph)
            {
                case Glyph.Dot:
                    using (var brush = new SolidBrush(Color.White))
                    {
                        g.FillEllipse(brush, new Rectangle(12, 12, 9, 9));
                    }

                    break;

                case Glyph.Bar:
                    using (var brush = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(brush, new Rectangle(8, 14, 17, 5));
                    }

                    break;
            }
        }

        IntPtr handle = bitmap.GetHicon();
        _handles.Add(handle);
        return Icon.FromHandle(handle);
    }

    public void Dispose()
    {
        Watching.Dispose();
        Suppressed.Dispose();
        Disabled.Dispose();
        App.Dispose();

        foreach (IntPtr handle in _handles)
        {
            NativeMethods.DestroyIcon(handle);
        }

        _handles.Clear();
    }
}
