using LivePaper.Core.Win32;
using Xunit;

namespace LivePaper.Core.Tests;

public class WorkerWIntegrationTests
{
    [Fact]
    public void DisplayMonitorHelper_FindsAtLeastOnePrimaryMonitor()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        var monitors = DisplayMonitorHelper.GetMonitors();

        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, m => m.IsPrimary);
        foreach (var m in monitors)
        {
            Assert.True(m.Bounds.Width > 0);
            Assert.True(m.Bounds.Height > 0);
        }
    }

    [Fact]
    public void WorkerWInjector_DiscoverOrSpawnWorkerW_FindsValidTargetBehindIcons()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        var injector = new WorkerWInjector();

        DesktopShellContext context = injector.DiscoverOrSpawnWorkerW();

        Assert.True(context.IsValid, $"Invalid WorkerW context: {context.FormatSummary()}");
        Assert.NotEqual(IntPtr.Zero, context.ProgmanHandle);
        Assert.NotEqual(IntPtr.Zero, context.ShellDefViewHandle);
        Assert.NotEqual(IntPtr.Zero, context.FolderListViewHandle);
        Assert.NotEqual(IntPtr.Zero, context.TargetWorkerWHandle);
        Assert.True(context.IsTargetBehindIcons);
    }

    [Fact]
    public void WallpaperWindowHost_Start_InjectsBehindDesktopIconsAndPassesHitTest()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        var injector = new WorkerWInjector();
        var primary = DisplayMonitorHelper.GetPrimaryMonitor();
        Assert.NotNull(primary);

        using var host = new WallpaperWindowHost(injector);
        DesktopAttachmentVerification verification = host.Start(
            primary!.Bounds,
            new HostVisualOptions(20, 60, 90, true, "LivePaper xUnit Verification"));

        Assert.True(verification.Passed, $"Attachment verification failed: {verification.Notes}");
        Assert.True(verification.IsWindowValid);
        Assert.True(verification.IsWindowVisible);
        Assert.Equal(verification.ExpectedParentHandle, verification.ActualParentHandle);
        Assert.True(verification.HasChildStyle);
        Assert.True(verification.LacksPopupStyle);
        Assert.True(verification.HasInputTransparentExStyles);
        Assert.True(verification.IsBehindDesktopIcons);
        Assert.Equal(primary.Bounds.Width, verification.WindowRect.Width);
        Assert.Equal(primary.Bounds.Height, verification.WindowRect.Height);

        // Verify WM_NCHITTEST returns HTTRANSPARENT (-1) and WM_MOUSEACTIVATE returns MA_NOACTIVATE (3)
        Win32Native.SendMessageTimeout(
            host.Handle,
            Win32Native.WM_NCHITTEST,
            UIntPtr.Zero,
            IntPtr.Zero,
            Win32Native.SendMessageTimeoutFlags.SMTO_NORMAL,
            500,
            out UIntPtr hitResult);
        Assert.Equal(unchecked((ulong)Win32Native.HTTRANSPARENT.ToInt64()), hitResult.ToUInt64());

        Win32Native.SendMessageTimeout(
            host.Handle,
            Win32Native.WM_MOUSEACTIVATE,
            UIntPtr.Zero,
            IntPtr.Zero,
            Win32Native.SendMessageTimeoutFlags.SMTO_NORMAL,
            500,
            out UIntPtr activateResult);
        Assert.Equal((ulong)Win32Native.MA_NOACTIVATE.ToInt64(), activateResult.ToUInt64());

        // Verify ChildWindowFromPointEx on the shell container hits SHELLDLL_DefView (desktop icons), NEVER TargetWorkerW or our host.
        var context = host.ShellContext!;
        var probePoint = new Win32Native.POINT(primary.Bounds.Width / 2, primary.Bounds.Height / 2);
        if (context.Topology == DesktopShellTopology.RaisedProgmanChildWorkerW ||
            context.Topology == DesktopShellTopology.ProgmanDirectBehindIcons)
        {
            IntPtr hitChild = Win32Native.ChildWindowFromPointEx(
                context.ProgmanHandle,
                probePoint,
                Win32Native.CWP_SKIPINVISIBLE | Win32Native.CWP_SKIPDISABLED);
            Assert.Equal(context.ShellDefViewHandle, hitChild);
        }

        // Verify clean disposal destroys the native host window
        IntPtr oldHwnd = host.Handle;
        host.Dispose();
        Assert.False(Win32Native.IsWindow(oldHwnd));
    }
}
