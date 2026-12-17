using System.Runtime.InteropServices;

namespace LivePaper.Core.Win32;

/// <summary>
/// Represents metadata and virtual-screen pixel bounds for an active display monitor.
/// </summary>
public sealed record DisplayMonitorInfo(
    IntPtr Handle,
    string DeviceName,
    bool IsPrimary,
    Win32Native.RECT Bounds,
    Win32Native.RECT WorkingArea);

/// <summary>
/// Enumerates physical/logical display monitors via Win32 EnumDisplayMonitors.
/// </summary>
public static class DisplayMonitorHelper
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    /// <summary>
    /// Returns all active monitors ordered with the primary monitor first.
    /// </summary>
    public static IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var monitors = new List<DisplayMonitorInfo>();

        Win32Native.EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMonitor, IntPtr hdcMonitor, ref Win32Native.RECT lprcMonitor, IntPtr dwData) =>
            {
                var info = new Win32Native.MONITORINFOEX
                {
                    cbSize = (uint)Marshal.SizeOf<Win32Native.MONITORINFOEX>(),
                    szDevice = string.Empty
                };

                if (Win32Native.GetMonitorInfo(hMonitor, ref info))
                {
                    monitors.Add(new DisplayMonitorInfo(
                        hMonitor,
                        info.szDevice.TrimEnd('\0'),
                        (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                        info.rcMonitor,
                        info.rcWork));
                }

                return true;
            },
            IntPtr.Zero);

        return monitors
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ToList();
    }

    public static DisplayMonitorInfo? GetPrimaryMonitor() =>
        GetMonitors().FirstOrDefault(m => m.IsPrimary) ?? GetMonitors().FirstOrDefault();

    public static Win32Native.RECT GetVirtualScreenBounds()
    {
        int x = Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN);
        int y = Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN);
        int w = Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN);
        int h = Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN);
        return new Win32Native.RECT(x, y, x + w, y + h);
    }
}
