using System.ComponentModel;
using System.Runtime.InteropServices;
using LivePaper.Core.Win32;

namespace LivePaper.Core.Lifecycle;

/// <summary>
/// Hidden message-only window on a dedicated thread that observes system lifecycle events
/// (Phase 3): AC/battery transitions (<c>WM_POWERBROADCAST/PBT_APMPOWERSTATUSCHANGE</c>, Task 3.2),
/// sleep/wake (<c>PBT_APMSUSPEND</c>/<c>PBT_APMRESUMEAUTOMATIC</c> via
/// <c>PowerRegisterSuspendResumeNotification</c>) and lock/unlock (<c>WM_WTSSESSION_CHANGE</c>,
/// Task 3.3), plus Explorer restart (<c>TaskbarCreated</c>, Task 3.4). Raises managed events;
/// subscribers marshal to their own threads.
/// </summary>
public sealed class PowerStateObserver : IDisposable
{
    private readonly object _sync = new();
    private Thread? _thread;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private string? _className;
    private IntPtr _hwnd;
    private IntPtr _powerRegistration;
    private uint _taskbarCreatedMessage;
    private volatile bool _disposed;

    public event EventHandler<bool>? OnBatteryChanged;
    public event EventHandler? SystemSuspended;
    public event EventHandler? SystemResumed;
    public event EventHandler<bool>? SessionLockChanged;
    public event EventHandler? ExplorerRestarted;
    public event EventHandler? DisplayGeometryChanged;

    /// <summary>Current AC/battery state, seeded at start and refreshed on every change broadcast.</summary>
    public bool IsOnBattery { get; private set; } = ReadOnBattery();

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_thread is not null)
            {
                throw new InvalidOperationException("PowerStateObserver is already started.");
            }

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;

            _thread = new Thread(() => RunMessageLoop(ready, ref startupError))
            {
                IsBackground = true,
                Name = "LivePaper.PowerStateObserver"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();

            if (startupError is not null)
            {
                throw new InvalidOperationException("Failed to start PowerStateObserver.", startupError);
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

        _hwnd = IntPtr.Zero;
        _wndProcDelegate = null;
    }

    private static bool ReadOnBattery() =>
        Win32Native.GetSystemPowerStatus(out Win32Native.SYSTEM_POWER_STATUS status) && status.ACLineStatus == 0;

    private void RunMessageLoop(ManualResetEventSlim ready, ref Exception? startupError)
    {
        IntPtr hInstance = Win32Native.GetModuleHandle(null);
        string className = $"LivePaper_PowerObserver_{Guid.NewGuid():N}";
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
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed for observer window.");
            }

            IntPtr hwnd = Win32Native.CreateWindowEx(
                0,
                className,
                "LivePaper Power Observer",
                0,
                0, 0, 0, 0,
                Win32Native.HWND_MESSAGE,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed for observer window.");
            }

            _hwnd = hwnd;
            _taskbarCreatedMessage = Win32Native.RegisterWindowMessage("TaskbarCreated");

            // TEMP-BISECT O4: power registration on, WTS removed
            if (Win32Native.PowerRegisterSuspendResumeNotification(
                    Win32Native.DeviceNotifyWindowHandle, hwnd, out _powerRegistration) != 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "PowerRegisterSuspendResumeNotification failed.");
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
            case Win32Native.WM_DISPLAYCHANGE:
            case Win32Native.WM_DPICHANGED:
                DisplayGeometryChanged?.Invoke(this, EventArgs.Empty);
                return IntPtr.Zero;

            case Win32Native.WM_POWERBROADCAST:
                switch ((uint)wParam.ToInt64())
                {
                    case Win32Native.PBT_APMPOWERSTATUSCHANGE:
                        IsOnBattery = ReadOnBattery();
                        OnBatteryChanged?.Invoke(this, IsOnBattery);
                        break;
                    case Win32Native.PBT_APMSUSPEND:
                        SystemSuspended?.Invoke(this, EventArgs.Empty);
                        break;
                    case Win32Native.PBT_APMRESUMEAUTOMATIC:
                        SystemResumed?.Invoke(this, EventArgs.Empty);
                        break;
                }
                return IntPtr.Zero;

            case Win32Native.WM_WTSSESSION_CHANGE:
                switch ((uint)wParam.ToInt64())
                {
                    case Win32Native.WTS_SESSION_LOCK:
                        SessionLockChanged?.Invoke(this, true);
                        break;
                    case Win32Native.WTS_SESSION_UNLOCK:
                        SessionLockChanged?.Invoke(this, false);
                        break;
                }
                return IntPtr.Zero;

            case Win32Native.WM_CLOSE:
                if (_powerRegistration != IntPtr.Zero)
                {
                    Win32Native.PowerUnregisterSuspendResumeNotification(_powerRegistration);
                    _powerRegistration = IntPtr.Zero;
                }

                Win32Native.WTSUnRegisterSessionNotification(hWnd);
                Win32Native.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case Win32Native.WM_DESTROY:
                Win32Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            ExplorerRestarted?.Invoke(this, EventArgs.Empty);
            return IntPtr.Zero;
        }

        return Win32Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }
}
