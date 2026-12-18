using System.ComponentModel;
using System.Runtime.InteropServices;
using LivePaper.Core.Win32;

namespace LivePaper.App;

/// <summary>
/// System tray utility (Phase 4, Task 4.1): a <c>Shell_NotifyIcon</c> icon owned by a hidden
/// message-only window on its own thread, with a right-click context menu (Play/Pause, Mute,
/// Next, Select Monitor, Settings, Exit) and double-click to open the library window.
/// Menu selections are returned synchronously via <c>TPM_RETURNCMD</c> and surfaced as command ids.
/// </summary>
internal sealed class TrayIconController : IDisposable
{
    public const int IdPlayPause = 1001;
    public const int IdMute = 1002;
    public const int IdNext = 1003;
    public const int IdMonitorBase = 2000;
    public const int IdAllMonitors = 2990;
    public const int IdSettings = 3001;
    public const int IdExit = 3002;

    /// <summary>Snapshot the menu is built from; supplied by the window so items reflect live state.</summary>
    internal readonly record struct TrayMenuState(
        bool HasPlayer,
        bool IsPlaying,
        bool IsMuted,
        bool NextEnabled,
        IReadOnlyList<(string DeviceName, bool IsPrimary)> Monitors,
        string? ActiveMonitorKey);

    private Thread? _thread;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private string? _className;
    private IntPtr _hwnd;
    private IntPtr _icon;
    private volatile bool _disposed;

    public Func<TrayMenuState>? StateProvider { get; set; }
    public event EventHandler<int>? CommandSelected;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (this)
        {
            if (_thread is not null)
            {
                throw new InvalidOperationException("TrayIconController is already started.");
            }

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;

            _thread = new Thread(() => RunMessageLoop(ready, ref startupError))
            {
                IsBackground = true,
                Name = "LivePaper.TrayIcon"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();

            if (startupError is not null)
            {
                throw new InvalidOperationException("Failed to start TrayIconController.", startupError);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero && Win32Native.IsWindow(hwnd))
        {
            Win32Native.PostMessage(hwnd, Win32Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        if (_thread is not null && _thread.IsAlive && Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(3));
        }

        if (_icon != IntPtr.Zero)
        {
            ShellNotifyNative.DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }

        _hwnd = IntPtr.Zero;
        _wndProcDelegate = null;
    }

    private void RunMessageLoop(ManualResetEventSlim ready, ref Exception? startupError)
    {
        IntPtr hInstance = Win32Native.GetModuleHandle(null);
        string className = $"LivePaper_Tray_{Guid.NewGuid():N}";
        _className = className;

        try
        {
            _wndProcDelegate = WndProc;
            IntPtr wndProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);

            var wc = new Win32Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                lpfnWndProc = wndProcPtr,
                hInstance = hInstance,
                hCursor = IntPtr.Zero,
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = className,
                hIcon = IntPtr.Zero,
                hIconSm = IntPtr.Zero
            };

            if (Win32Native.RegisterClassEx(ref wc) == 0)
            {
                throw new InvalidOperationException("RegisterClassEx failed for tray window.");
            }

            IntPtr hwnd = Win32Native.CreateWindowEx(
                0,
                className,
                "LivePaper Tray",
                0,
                0, 0, 0, 0,
                Win32Native.HWND_MESSAGE,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException("CreateWindowEx failed for tray window.");
            }

            _hwnd = hwnd;
            _icon = TrayIconFactory.Create(Path.Combine(AppContext.BaseDirectory, "assets", "livepaper.ico"));

            var data = new ShellNotifyNative.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<ShellNotifyNative.NOTIFYICONDATAW>(),
                hWnd = hwnd,
                uID = 1,
                uFlags = ShellNotifyNative.NIF_MESSAGE | ShellNotifyNative.NIF_ICON |
                         ShellNotifyNative.NIF_TIP | ShellNotifyNative.NIF_SHOWTIP,
                uCallbackMessage = ShellNotifyNative.WM_TRAYCALLBACK,
                hIcon = _icon,
                szTip = "LivePaper — live video wallpaper"
            };

            if (!ShellNotifyNative.Shell_NotifyIconW(ShellNotifyNative.NIM_ADD, ref data))
            {
                throw new InvalidOperationException("Shell_NotifyIconW(NIM_ADD) failed.");
            }
        }
        catch (Exception ex)
        {
            startupError = ex;
            ready.Set();
            return;
        }

        ready.Set();

        while (Win32Native.GetMessage(out Win32Native.MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32Native.TranslateMessage(ref msg);
            Win32Native.DispatchMessage(ref msg);
        }

        if (_className is not null)
        {
            Win32Native.UnregisterClass(_className, hInstance);
            _className = null;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case ShellNotifyNative.WM_TRAYCALLBACK:
                switch ((uint)lParam.ToInt64())
                {
                    case ShellNotifyNative.WM_RBUTTONUP:
                        ShowContextMenu();
                        break;
                    case ShellNotifyNative.WM_LBUTTONDBLCLK:
                        CommandSelected?.Invoke(this, IdSettings);
                        break;
                }
                return IntPtr.Zero;

            case Win32Native.WM_CLOSE:
                var data = new ShellNotifyNative.NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<ShellNotifyNative.NOTIFYICONDATAW>(),
                    hWnd = hWnd,
                    uID = 1
                };
                ShellNotifyNative.Shell_NotifyIconW(ShellNotifyNative.NIM_DELETE, ref data);
                Win32Native.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case Win32Native.WM_DESTROY:
                Win32Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return Win32Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        TrayMenuState state = StateProvider?.Invoke() ?? new TrayMenuState(false, false, true, false, Array.Empty<(string, bool)>(), null);

        IntPtr menu = ShellNotifyNative.CreatePopupMenu();
        IntPtr monitorSub = ShellNotifyNative.CreatePopupMenu();
        try
        {
            uint playFlags = ShellNotifyNative.MF_STRING | (state.HasPlayer ? 0 : ShellNotifyNative.MF_GRAYED);
            ShellNotifyNative.AppendMenuW(menu, playFlags, (UIntPtr)IdPlayPause, state.IsPlaying ? "Pause" : "Play");
            ShellNotifyNative.AppendMenuW(menu, playFlags, (UIntPtr)IdMute, state.IsMuted ? "Unmute" : "Mute");
            ShellNotifyNative.AppendMenuW(
                menu,
                ShellNotifyNative.MF_STRING | (state.NextEnabled ? 0 : ShellNotifyNative.MF_GRAYED),
                (UIntPtr)IdNext,
                "Next");
            ShellNotifyNative.AppendMenuW(menu, ShellNotifyNative.MF_SEPARATOR, UIntPtr.Zero, null);

            ShellNotifyNative.AppendMenuW(
                monitorSub,
                ShellNotifyNative.MF_STRING | (state.ActiveMonitorKey is null ? ShellNotifyNative.MF_CHECKED : 0),
                (UIntPtr)IdAllMonitors,
                "All monitors");
            for (int i = 0; i < state.Monitors.Count; i++)
            {
                (string deviceName, bool isPrimary) = state.Monitors[i];
                bool active = state.ActiveMonitorKey == deviceName;
                ShellNotifyNative.AppendMenuW(
                    monitorSub,
                    ShellNotifyNative.MF_STRING | (active ? ShellNotifyNative.MF_CHECKED : 0),
                    (UIntPtr)(IdMonitorBase + i),
                    deviceName + (isPrimary ? " (Primary)" : string.Empty));
            }

            ShellNotifyNative.AppendMenuW(menu, ShellNotifyNative.MF_POPUP, (UIntPtr)monitorSub.ToInt64(), "Select Monitor");
            ShellNotifyNative.AppendMenuW(menu, ShellNotifyNative.MF_SEPARATOR, UIntPtr.Zero, null);
            ShellNotifyNative.AppendMenuW(menu, ShellNotifyNative.MF_STRING, (UIntPtr)IdSettings, "Settings");
            ShellNotifyNative.AppendMenuW(menu, ShellNotifyNative.MF_STRING, (UIntPtr)IdExit, "Exit");

            if (!ShellNotifyNative.GetCursorPos(out Win32Native.POINT cursor))
            {
                return;
            }

            // Required so the menu dismisses when clicking outside it.
            ShellNotifyNative.SetForegroundWindow(_hwnd);
            int command = ShellNotifyNative.TrackPopupMenuEx(
                menu,
                ShellNotifyNative.TPM_LEFTALIGN | ShellNotifyNative.TPM_RIGHTBUTTON | ShellNotifyNative.TPM_RETURNCMD,
                cursor.X,
                cursor.Y,
                _hwnd,
                IntPtr.Zero);

            if (command != 0)
            {
                CommandSelected?.Invoke(this, command);
            }
        }
        finally
        {
            ShellNotifyNative.DestroyMenu(monitorSub);
            ShellNotifyNative.DestroyMenu(menu);
        }
    }
}

/// <summary>Loads the shared LivePaper icon for the system tray.</summary>
internal static class TrayIconFactory
{
    private const uint ImageIcon = 1;
    private const uint LoadFromFile = 0x00000010;
    private const uint DefaultSize = 0x00000040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern IntPtr LoadImage(
        IntPtr instance,
        string name,
        uint type,
        int width,
        int height,
        uint flags);

    public static IntPtr Create(string iconPath)
    {
        IntPtr icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LoadFromFile | DefaultSize);
        if (icon == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to load the LivePaper icon from '{iconPath}'.");
        }
        return icon;
    }
}
