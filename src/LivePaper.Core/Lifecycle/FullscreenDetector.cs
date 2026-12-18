using LivePaper.Core.Win32;

namespace LivePaper.Core.Lifecycle;

/// <summary>
/// Detects when a foreground application fully covers a display (Task 3.1), so playback on that
/// monitor can pause while gaming or working fullscreen. A window counts as fullscreen only when its
/// rectangle covers the whole monitor rectangle; maximized windows leave the taskbar strip visible
/// and therefore do not qualify.
/// </summary>
public static class FullscreenDetector
{
    /// <summary>Shell windows that legitimately span the monitor but are not "an app covering it".</summary>
    private static readonly string[] ShellWindowClasses =
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Shell_DesktopWndClass",
        "SysListView32"
    };

    /// <summary>Class prefix of our own injected wallpaper hosts, which must never pause themselves.</summary>
    private const string OwnHostClassPrefix = "LivePaper_WallpaperHost_";

    /// <summary>
    /// True when the current foreground window is a visible non-shell window whose bounds cover
    /// <paramref name="monitorBounds"/> entirely.
    /// </summary>
    public static bool IsMonitorObscured(Win32Native.RECT monitorBounds)
    {
        IntPtr foreground = Win32Native.GetForegroundWindow();
        if (foreground == IntPtr.Zero || !Win32Native.IsWindowVisible(foreground))
        {
            return false;
        }

        string className = Win32Native.GetWindowClassName(foreground);
        if (IsIgnoredClass(className))
        {
            return false;
        }

        if (!Win32Native.GetWindowRect(foreground, out Win32Native.RECT rect))
        {
            return false;
        }

        return Covers(rect, monitorBounds);
    }

    /// <summary>Pure containment test: <paramref name="outer"/> spans at least <paramref name="inner"/>.</summary>
    public static bool Covers(Win32Native.RECT outer, Win32Native.RECT inner) =>
        outer.Left <= inner.Left &&
        outer.Top <= inner.Top &&
        outer.Right >= inner.Right &&
        outer.Bottom >= inner.Bottom;

    private static bool IsIgnoredClass(string className) =>
        className.Length == 0 ||
        className.AsSpan().StartsWith(OwnHostClassPrefix, StringComparison.Ordinal) ||
        Array.IndexOf(ShellWindowClasses, className) >= 0;
}
