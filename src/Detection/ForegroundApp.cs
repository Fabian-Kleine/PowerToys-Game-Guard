namespace PowerToysGameGuard.Detection;

/// <summary>
/// Identity of the current foreground window. <see cref="ProcessName"/> is always
/// available; <see cref="ImagePath"/> is best effort and null for elevated targets,
/// which is why exclusion matching keys on the name.
/// </summary>
internal sealed record ForegroundApp(
    IntPtr Hwnd,
    uint ProcessId,
    string ProcessName,
    string? ImagePath,
    string WindowTitle,
    string ClassName)
{
    public string ExeName => ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        ? ProcessName
        : ProcessName + ".exe";
}
