using LivePaper.Core.Win32;
using Xunit;

namespace LivePaper.Core.Tests;

public class MultiMonitorIntegrationTests
{
    [Fact]
    public void StartAll_InjectsOneVerifiedHostPerMonitor()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        var monitors = DisplayMonitorHelper.GetMonitors();
        Assert.NotEmpty(monitors);

        using var controller = new MultiMonitorWallpaperController();
        IReadOnlyList<MonitorWallpaperSlot> slots = controller.StartAll();

        try
        {
            Assert.Equal(monitors.Count, slots.Count);
            Assert.True(controller.IsRunning);

            for (int i = 0; i < slots.Count; i++)
            {
                MonitorWallpaperSlot slot = slots[i];
                Assert.Equal(monitors[i].DeviceName, slot.Monitor.DeviceName);
                Assert.True(slot.Host.IsRunning);
                Assert.True(slot.Host.UsesDxgiPresenter);
                Assert.True(
                    slot.Verification.Passed,
                    $"{slot.Monitor.DeviceName} attachment failed: {slot.Verification.Notes}");
                Assert.True(slot.Verification.IsBehindDesktopIcons);
                Assert.Equal(slot.Monitor.Bounds.Width, slot.Verification.WindowRect.Width);
                Assert.Equal(slot.Monitor.Bounds.Height, slot.Verification.WindowRect.Height);
            }

            // All hosts must share the same desktop WorkerW parent.
            Assert.Single(slots.Select(s => s.Verification.ExpectedParentHandle).Distinct());

            // Refresh without any display change must be a no-op.
            Assert.False(controller.RefreshMonitors());
        }
        finally
        {
            IntPtr[] hwnds = slots.Select(s => s.Host.Handle).ToArray();
            controller.Dispose();
            Assert.False(controller.IsRunning);
            foreach (IntPtr hwnd in hwnds)
            {
                Assert.False(Win32Native.IsWindow(hwnd));
            }
        }
    }
}
