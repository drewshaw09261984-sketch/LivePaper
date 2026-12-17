using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LivePaper.Core.Win32;

/// <summary>
/// Discovers and spawns the Windows desktop WorkerW layer behind desktop icons (SysListView32)
/// across both classic Windows 10/11 and Windows 11 24H2+ raised-desktop shell topologies,
/// and injects/verifies native host windows inside that layer.
/// </summary>
public sealed class WorkerWInjector
{
    private const uint SpawnTimeoutMs = 1000;

    /// <summary>
    /// Triggers Progman (0x052C) if needed and resolves the WorkerW handle behind SHELLDLL_DefView.
    /// </summary>
    public DesktopShellContext DiscoverOrSpawnWorkerW()
    {
        IntPtr progman = Win32Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            return new DesktopShellContext(
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                DesktopShellTopology.Unknown, 0, false,
                "Could not locate Progman window (Windows Explorer shell may not be running).");
        }

        Win32Native.GetWindowThreadProcessId(progman, out uint explorerPid);

        // Step 1: Send 0x052C (wParam=0xD, lParam=0x1) to tell Progman to spawn the WorkerW layer.
        SendSpawnWorkerMessage(progman, new UIntPtr(0x0D), new IntPtr(0x01));

        var context = ProbeShellTopology(progman, explorerPid);
        if (context.IsValid)
        {
            return context;
        }

        // Fallback: some Windows builds respond to (0, 0) if (0xD, 0x1) didn't split/create WorkerW.
        SendSpawnWorkerMessage(progman, UIntPtr.Zero, IntPtr.Zero);
        context = ProbeShellTopology(progman, explorerPid);
        return context;
    }

    /// <summary>
    /// Inspects the current shell hierarchy without sending 0x052C. Useful for diagnostics.
    /// </summary>
    public DesktopShellContext InspectCurrentTopology()
    {
        IntPtr progman = Win32Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            return new DesktopShellContext(
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                DesktopShellTopology.Unknown, 0, false,
                "Could not locate Progman window.");
        }

        Win32Native.GetWindowThreadProcessId(progman, out uint explorerPid);
        return ProbeShellTopology(progman, explorerPid);
    }

    /// <summary>
    /// Parents <paramref name="hostHwnd"/> into the discovered desktop WorkerW and positions it
    /// to cover <paramref name="screenBounds"/> (mapped to WorkerW client coordinates).
    /// </summary>
    public void AttachWindowToWorkerW(IntPtr hostHwnd, DesktopShellContext context, Win32Native.RECT screenBounds)
    {
        if (hostHwnd == IntPtr.Zero || !Win32Native.IsWindow(hostHwnd))
        {
            throw new ArgumentException("Invalid window handle.", nameof(hostHwnd));
        }

        if (!context.IsValid)
        {
            throw new InvalidOperationException($"Cannot attach to invalid WorkerW context: {context.FormatSummary()}");
        }

        // Per MSDN SetParent guidance: clear WS_POPUP / framing styles and set WS_CHILD before SetParent.
        uint style = Win32Native.GetWindowStyle(hostHwnd);
        style &= ~(Win32Native.WS_POPUP | Win32Native.WS_CAPTION | Win32Native.WS_THICKFRAME |
                   Win32Native.WS_BORDER | Win32Native.WS_SYSMENU | Win32Native.WS_MINIMIZEBOX |
                   Win32Native.WS_MAXIMIZEBOX);
        style |= Win32Native.WS_CHILD | Win32Native.WS_CLIPSIBLINGS | Win32Native.WS_CLIPCHILDREN;
        Win32Native.SetWindowStyle(hostHwnd, style);

        uint exStyle = Win32Native.GetWindowExStyle(hostHwnd);
        exStyle &= ~Win32Native.WS_EX_APPWINDOW;
        exStyle |= Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_NOACTIVATE |
                   Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOPARENTNOTIFY;
        Win32Native.SetWindowExStyle(hostHwnd, exStyle);

        IntPtr parentTarget = context.TargetWorkerWHandle;
        IntPtr prevParent = Win32Native.SetParent(hostHwnd, parentTarget);
        if (prevParent == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetParent failed while injecting into WorkerW.");
        }

        // Convert virtual-screen coordinates into parentTarget's client coordinate space.
        Win32Native.RECT clientRect = Win32Native.ScreenRectToClientRect(parentTarget, screenBounds);

        IntPtr insertAfter = context.Topology == DesktopShellTopology.ProgmanDirectBehindIcons
            ? context.ShellDefViewHandle
            : Win32Native.HWND_BOTTOM;

        if (!Win32Native.SetWindowPos(
                hostHwnd,
                insertAfter,
                clientRect.Left,
                clientRect.Top,
                clientRect.Width,
                clientRect.Height,
                Win32Native.SetWindowPosFlags.SWP_FRAMECHANGED |
                Win32Native.SetWindowPosFlags.SWP_NOACTIVATE |
                Win32Native.SetWindowPosFlags.SWP_SHOWWINDOW))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowPos failed after SetParent.");
        }

        Win32Native.InvalidateRect(hostHwnd, IntPtr.Zero, true);
        Win32Native.UpdateWindow(hostHwnd);
    }

    /// <summary>
    /// Verifies live Win32 parenting, window styles, visibility, and Z-order relative to desktop icons.
    /// </summary>
    public DesktopAttachmentVerification VerifyAttachment(IntPtr hostHwnd, DesktopShellContext context)
    {
        bool isValid = hostHwnd != IntPtr.Zero && Win32Native.IsWindow(hostHwnd);
        bool isVisible = isValid && Win32Native.IsWindowVisible(hostHwnd);
        IntPtr actualParent = isValid ? Win32Native.GetParent(hostHwnd) : IntPtr.Zero;

        uint style = isValid ? Win32Native.GetWindowStyle(hostHwnd) : 0;
        uint exStyle = isValid ? Win32Native.GetWindowExStyle(hostHwnd) : 0;

        bool hasChildStyle = (style & Win32Native.WS_CHILD) != 0;
        bool lacksPopupStyle = (style & Win32Native.WS_POPUP) == 0;
        const uint requiredEx = Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW;
        bool hasInputTransparentEx = (exStyle & requiredEx) == requiredEx;

        Win32Native.GetWindowRect(hostHwnd, out Win32Native.RECT rect);

        bool behindIcons = isValid && IsHostStrictlyBehindIcons(hostHwnd, actualParent, context);

        string notes = $"Style=0x{style:X8}, ExStyle=0x{exStyle:X8}, Topology={context.Topology}";
        return new DesktopAttachmentVerification(
            hostHwnd,
            context.TargetWorkerWHandle,
            actualParent,
            isValid,
            isVisible,
            hasChildStyle,
            lacksPopupStyle,
            hasInputTransparentEx,
            behindIcons,
            rect,
            notes);
    }

    private static void SendSpawnWorkerMessage(IntPtr progman, UIntPtr wParam, IntPtr lParam)
    {
        Win32Native.SendMessageTimeout(
            progman,
            Win32Native.WM_SPAWN_WORKER,
            wParam,
            lParam,
            Win32Native.SendMessageTimeoutFlags.SMTO_NORMAL | Win32Native.SendMessageTimeoutFlags.SMTO_ABORTIFHUNG,
            SpawnTimeoutMs,
            out _);
    }

    private static DesktopShellContext ProbeShellTopology(IntPtr progman, uint explorerPid)
    {
        // First check if SHELLDLL_DefView is directly inside Progman (Windows 11 24H2+ or unsplit).
        IntPtr progmanDefView = Win32Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (progmanDefView != IntPtr.Zero)
        {
            IntPtr listView = Win32Native.FindWindowEx(progmanDefView, IntPtr.Zero, "SysListView32", null);

            // Look for a child WorkerW inside Progman positioned behind SHELLDLL_DefView.
            IntPtr childWorkerW = FindMatchingChildWorkerW(progman, progmanDefView, explorerPid);
            if (childWorkerW != IntPtr.Zero)
            {
                EnsureWorkerWBehindDefView(progman, progmanDefView, childWorkerW);
                bool behind = IsChildSiblingBefore(progman, progmanDefView, childWorkerW);
                return new DesktopShellContext(
                    progman,
                    progman,
                    progmanDefView,
                    listView,
                    childWorkerW,
                    DesktopShellTopology.RaisedProgmanChildWorkerW,
                    explorerPid,
                    behind);
            }

            // If Progman uses WS_EX_NOREDIRECTIONBITMAP without a child WorkerW yet, allow direct Progman fallback behind SHELLDLL_DefView.
            return new DesktopShellContext(
                progman,
                progman,
                progmanDefView,
                listView,
                progman,
                DesktopShellTopology.ProgmanDirectBehindIcons,
                explorerPid,
                true);
        }

        // Classic Windows 10 & Windows 11 <= 23H2: enumerate top-level windows to locate the WorkerW hosting SHELLDLL_DefView.
        IntPtr foundShellHost = IntPtr.Zero;
        IntPtr foundDefView = IntPtr.Zero;

        Win32Native.EnumWindows((topWin, _) =>
        {
            IntPtr defView = Win32Native.FindWindowEx(topWin, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                foundShellHost = topWin;
                foundDefView = defView;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (foundShellHost == IntPtr.Zero || foundDefView == IntPtr.Zero)
        {
            return new DesktopShellContext(
                progman, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                DesktopShellTopology.Unknown, explorerPid, false,
                "Could not locate SHELLDLL_DefView in Progman or any top-level window.");
        }

        IntPtr foundListView = Win32Native.FindWindowEx(foundDefView, IntPtr.Zero, "SysListView32", null);

        // Locate the next top-level WorkerW sibling behind foundShellHost belonging to Explorer.
        IntPtr candidate = foundShellHost;
        IntPtr targetWorkerW = IntPtr.Zero;
        while (true)
        {
            candidate = Win32Native.FindWindowEx(IntPtr.Zero, candidate, "WorkerW", null);
            if (candidate == IntPtr.Zero)
            {
                break;
            }

            Win32Native.GetWindowThreadProcessId(candidate, out uint candidatePid);
            if (candidatePid == explorerPid)
            {
                targetWorkerW = candidate;
                break;
            }
        }

        if (targetWorkerW == IntPtr.Zero)
        {
            return new DesktopShellContext(
                progman, foundShellHost, foundDefView, foundListView, IntPtr.Zero,
                DesktopShellTopology.ClassicSiblingWorkerW, explorerPid, false,
                "Found SHELLDLL_DefView host, but no sibling Explorer WorkerW was found behind it.");
        }

        bool isBehind = IsTopLevelSiblingBefore(foundShellHost, targetWorkerW);
        return new DesktopShellContext(
            progman,
            foundShellHost,
            foundDefView,
            foundListView,
            targetWorkerW,
            DesktopShellTopology.ClassicSiblingWorkerW,
            explorerPid,
            isBehind);
    }

    private static IntPtr FindMatchingChildWorkerW(IntPtr progman, IntPtr defView, uint explorerPid)
    {
        // Prefer a WorkerW already positioned after SHELLDLL_DefView in Progman's child Z-order.
        IntPtr afterDefView = Win32Native.FindWindowEx(progman, defView, "WorkerW", null);
        while (afterDefView != IntPtr.Zero)
        {
            Win32Native.GetWindowThreadProcessId(afterDefView, out uint pid);
            if (pid == explorerPid)
            {
                return afterDefView;
            }
            afterDefView = Win32Native.FindWindowEx(progman, afterDefView, "WorkerW", null);
        }

        // Otherwise check any WorkerW child of Progman.
        IntPtr anyWorkerW = Win32Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        while (anyWorkerW != IntPtr.Zero)
        {
            Win32Native.GetWindowThreadProcessId(anyWorkerW, out uint pid);
            if (pid == explorerPid)
            {
                return anyWorkerW;
            }
            anyWorkerW = Win32Native.FindWindowEx(progman, anyWorkerW, "WorkerW", null);
        }

        return IntPtr.Zero;
    }

    private static void EnsureWorkerWBehindDefView(IntPtr progman, IntPtr defView, IntPtr workerW)
    {
        if (!IsChildSiblingBefore(progman, defView, workerW))
        {
            Win32Native.SetWindowPos(
                workerW,
                defView,
                0, 0, 0, 0,
                Win32Native.SetWindowPosFlags.SWP_NOMOVE |
                Win32Native.SetWindowPosFlags.SWP_NOSIZE |
                Win32Native.SetWindowPosFlags.SWP_NOACTIVATE);
        }
    }

    private static bool IsHostStrictlyBehindIcons(IntPtr hostHwnd, IntPtr actualParent, DesktopShellContext context)
    {
        return context.Topology switch
        {
            DesktopShellTopology.RaisedProgmanChildWorkerW =>
                actualParent == context.TargetWorkerWHandle &&
                Win32Native.GetParent(context.TargetWorkerWHandle) == context.ProgmanHandle &&
                IsChildSiblingBefore(context.ProgmanHandle, context.ShellDefViewHandle, context.TargetWorkerWHandle),

            DesktopShellTopology.ClassicSiblingWorkerW =>
                actualParent == context.TargetWorkerWHandle &&
                IsTopLevelSiblingBefore(context.ShellHostHandle, context.TargetWorkerWHandle),

            DesktopShellTopology.ProgmanDirectBehindIcons =>
                actualParent == context.ProgmanHandle &&
                IsChildSiblingBefore(context.ProgmanHandle, context.ShellDefViewHandle, hostHwnd),

            _ => false
        };
    }

    /// <summary>
    /// Walks child Z-order inside <paramref name="parent"/> (top to bottom via GW_CHILD -> GW_HWNDNEXT)
    /// and returns true iff <paramref name="frontChild"/> appears strictly before <paramref name="backChild"/>.
    /// </summary>
    public static bool IsChildSiblingBefore(IntPtr parent, IntPtr frontChild, IntPtr backChild)
    {
        IntPtr current = Win32Native.GetWindow(parent, Win32Native.GetWindowCmd.GW_CHILD);
        bool seenFront = false;
        while (current != IntPtr.Zero)
        {
            if (current == frontChild)
            {
                seenFront = true;
            }
            else if (current == backChild)
            {
                return seenFront;
            }
            current = Win32Native.GetWindow(current, Win32Native.GetWindowCmd.GW_HWNDNEXT);
        }
        return false;
    }

    /// <summary>
    /// Walks top-level Z-order (top to bottom) and returns true iff <paramref name="frontTopLevel"/>
    /// appears strictly before <paramref name="backTopLevel"/>.
    /// </summary>
    public static bool IsTopLevelSiblingBefore(IntPtr frontTopLevel, IntPtr backTopLevel)
    {
        IntPtr current = Win32Native.GetTopWindow(IntPtr.Zero);
        bool seenFront = false;
        while (current != IntPtr.Zero)
        {
            if (current == frontTopLevel)
            {
                seenFront = true;
            }
            else if (current == backTopLevel)
            {
                return seenFront;
            }
            current = Win32Native.GetWindow(current, Win32Native.GetWindowCmd.GW_HWNDNEXT);
        }
        return false;
    }
}
