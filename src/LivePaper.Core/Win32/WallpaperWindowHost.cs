using System.ComponentModel;
using System.Runtime.InteropServices;
using LivePaper.Core.Video;

namespace LivePaper.Core.Win32;

/// <summary>
/// Visual fill options for the Phase 1 native test host window.
/// </summary>
public readonly record struct HostVisualOptions(
    byte Red,
    byte Green,
    byte Blue,
    bool DrawDiagnosticOverlay = true,
    string? Label = null)
{
    public static HostVisualOptions Default => new(16, 48, 72, true, "LivePaper • Phase 1 WorkerW Host");
}

/// <summary>
/// A borderless, input-transparent native Win32 window hosted on its own dedicated message-pump thread
/// and injected behind desktop icons via <see cref="WorkerWInjector"/>.
/// Uses a D3D11/DXGI flip-model swapchain so DWM composites it cleanly behind icons across both
/// classic Windows 10/11 and Windows 11 24H2+/26H2 (<c>WS_EX_NOREDIRECTIONBITMAP</c> Progman).
/// </summary>
public sealed class WallpaperWindowHost : IDisposable
{
    private const uint WM_APPLY_BOUNDS = Win32Native.WM_APP + 1;
    private const uint WM_REATTACH = Win32Native.WM_APP + 2;
    private const uint WM_REDRAW_DXGI = Win32Native.WM_APP + 3;
    private const uint WM_UPDATE_VIDEO = Win32Native.WM_APP + 4;

    /// <summary>Drives video presentation from the window thread at roughly the display refresh rate.</summary>
    private const uint VideoRenderIntervalMs = 16;
    private static readonly UIntPtr VideoRenderTimerId = new(1);

    private readonly WorkerWInjector _injector;
    private readonly object _sync = new();

    private Thread? _windowThread;
    private IntPtr _hwnd;
    private string? _className;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private DxgiSurfacePresenter? _presenter;
    private DesktopShellContext? _shellContext;
    private Win32Native.RECT _screenBounds;
    private HostVisualOptions _visualOptions = HostVisualOptions.Default;
    private volatile IVideoPlayer? _videoPlayer;
    private bool _videoTimerActive;
    private volatile bool _disposed;

    public WallpaperWindowHost(WorkerWInjector? injector = null)
    {
        _injector = injector ?? new WorkerWInjector();
    }

    public IntPtr Handle => _hwnd;
    public DesktopShellContext? ShellContext => _shellContext;
    public Win32Native.RECT ScreenBounds => _screenBounds;
    public bool UsesDxgiPresenter => _presenter is not null;
    public bool IsRunning => _hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd);

    /// <summary>Currently attached video player, or null while showing the static fill.</summary>
    public IVideoPlayer? VideoPlayer => _videoPlayer;

    /// <summary>True once <see cref="Start"/> has produced a D3D11 device capable of hardware video decode.</summary>
    public bool SupportsVideoPlayback => _presenter is { SupportsVideoDecode: true };

    /// <summary>
    /// Discovers/spawns WorkerW, creates the native host window on a dedicated message thread,
    /// injects it behind desktop icons, presents the initial surface, and returns live verification.
    /// </summary>
    public DesktopAttachmentVerification Start(
        Win32Native.RECT? targetScreenBounds = null,
        HostVisualOptions? visualOptions = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("WallpaperWindowHost is already running.");
            }

            if (visualOptions is not null)
            {
                _visualOptions = visualOptions.Value;
            }

            var bounds = targetScreenBounds
                ?? DisplayMonitorHelper.GetPrimaryMonitor()?.Bounds
                ?? DisplayMonitorHelper.GetVirtualScreenBounds();
            _screenBounds = bounds;

            var context = _injector.DiscoverOrSpawnWorkerW();
            if (!context.IsValid)
            {
                throw new InvalidOperationException($"Failed to resolve desktop WorkerW: {context.FormatSummary()}");
            }
            _shellContext = context;

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;

            _windowThread = new Thread(() => RunMessageLoop(context, bounds, ready, ref startupError))
            {
                IsBackground = true,
                Name = "LivePaper.WallpaperWindowHost"
            };
            _windowThread.SetApartmentState(ApartmentState.STA);
            _windowThread.Start();

            ready.Wait();

            if (startupError is not null)
            {
                throw new InvalidOperationException("Failed to start WallpaperWindowHost.", startupError);
            }

            return _injector.VerifyAttachment(_hwnd, context);
        }
    }

    /// <summary>
    /// Updates the rendered fill color and optional diagnostic overlay, triggering an immediate present/repaint.
    /// </summary>
    public void SetVisualOptions(HostVisualOptions options)
    {
        _visualOptions = options;
        if (_hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd))
        {
            Win32Native.PostMessage(_hwnd, WM_REDRAW_DXGI, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>
    /// Moves and resizes the host window to match new virtual-screen coordinates.
    /// </summary>
    public void UpdateBounds(Win32Native.RECT newScreenBounds)
    {
        _screenBounds = newScreenBounds;
        if (_hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd))
        {
            Win32Native.PostMessage(_hwnd, WM_APPLY_BOUNDS, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>
    /// Re-discovers WorkerW (e.g., after Explorer restart or display change) and re-attaches this host.
    /// </summary>
    public DesktopAttachmentVerification Reattach(Win32Native.RECT? newScreenBounds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var context = _injector.DiscoverOrSpawnWorkerW();
        if (!context.IsValid)
        {
            throw new InvalidOperationException($"Failed to re-discover WorkerW: {context.FormatSummary()}");
        }

        _shellContext = context;
        if (newScreenBounds is not null)
        {
            _screenBounds = newScreenBounds.Value;
        }

        if (_hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd))
        {
            Win32Native.PostMessage(_hwnd, WM_REATTACH, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(50);
        }

        return _injector.VerifyAttachment(_hwnd, context);
    }

    /// <summary>
    /// Runs Win32 attachment and Z-order verification against the active host window.
    /// </summary>
    public DesktopAttachmentVerification Verify()
    {
        if (_shellContext is null || _hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Host has not been started.");
        }
        return _injector.VerifyAttachment(_hwnd, _shellContext);
    }

    /// <summary>
    /// Creates an <see cref="IVideoPlayer"/> bound to this host's D3D11 device, so decoded frames transfer
    /// straight into the wallpaper swapchain. Requires <see cref="Start"/> to have run.
    /// </summary>
    public IVideoPlayer CreateVideoPlayer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_presenter is null)
        {
            throw new InvalidOperationException("Host has not been started, so no D3D11 device is available.");
        }

        if (!_presenter.SupportsVideoDecode)
        {
            throw new NotSupportedException(
                "The D3D11 device was created without video support, so hardware video decoding is unavailable.");
        }

        return new MediaEngineVideoPlayer(_presenter.Device);
    }

    /// <summary>
    /// Attaches <paramref name="player"/> and starts the presentation timer, replacing (and disposing) any
    /// previous player. The host takes ownership: disposing the host disposes the attached player.
    /// Pass null to detach and fall back to the static fill.
    /// </summary>
    public void SetVideoPlayer(IVideoPlayer? player)
    {
        IVideoPlayer? previous = _videoPlayer;
        _videoPlayer = player;

        if (!ReferenceEquals(previous, player))
        {
            previous?.Dispose();
        }

        if (_hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd))
        {
            Win32Native.PostMessage(_hwnd, WM_UPDATE_VIDEO, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Release the media engine before the presenter tears down the D3D11 device it decodes into.
        IVideoPlayer? player = _videoPlayer;
        _videoPlayer = null;
        player?.Dispose();

        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero && Win32Native.IsWindow(hwnd))
        {
            Win32Native.PostMessage(hwnd, Win32Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        if (_windowThread is not null && _windowThread.IsAlive && Thread.CurrentThread != _windowThread)
        {
            _windowThread.Join(TimeSpan.FromSeconds(3));
        }

        _hwnd = IntPtr.Zero;
        _wndProcDelegate = null;
    }

    private void RunMessageLoop(
        DesktopShellContext context,
        Win32Native.RECT bounds,
        ManualResetEventSlim ready,
        ref Exception? startupError)
    {
        IntPtr hInstance = Win32Native.GetModuleHandle(null);
        string className = $"LivePaper_WallpaperHost_{Guid.NewGuid():N}";
        _className = className;

        try
        {
            Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

            _wndProcDelegate = WndProc;
            IntPtr wndProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);

            var wc = new Win32Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                style = Win32Native.CS_HREDRAW | Win32Native.CS_VREDRAW,
                lpfnWndProc = wndProcPtr,
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = hInstance,
                hIcon = IntPtr.Zero,
                hCursor = Win32Native.LoadCursor(IntPtr.Zero, Win32Native.IDC_ARROW),
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = className,
                hIconSm = IntPtr.Zero
            };

            ushort atom = Win32Native.RegisterClassEx(ref wc);
            if (atom == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed.");
            }

            const uint exStyle = Win32Native.WS_EX_NOREDIRECTIONBITMAP |
                                 Win32Native.WS_EX_TRANSPARENT |
                                 Win32Native.WS_EX_NOACTIVATE |
                                 Win32Native.WS_EX_TOOLWINDOW |
                                 Win32Native.WS_EX_NOPARENTNOTIFY;

            IntPtr hwnd = Win32Native.CreateWindowEx(
                exStyle,
                className,
                "LivePaper Wallpaper Host",
                Win32Native.WS_POPUP | Win32Native.WS_CLIPSIBLINGS | Win32Native.WS_CLIPCHILDREN,
                bounds.Left,
                bounds.Top,
                Math.Max(1, bounds.Width),
                Math.Max(1, bounds.Height),
                IntPtr.Zero,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed.");
            }

            _hwnd = hwnd;
            _injector.AttachWindowToWorkerW(hwnd, context, bounds);

            _presenter = DxgiSurfacePresenter.TryCreate(hwnd, bounds.Width, bounds.Height);
            if (_presenter is not null)
            {
                _presenter.RenderAndPresent(_visualOptions, DrawDiagnosticGrid);
            }
            else
            {
                // Fallback to GDI surface if D3D11/DXGI initialization fails.
                uint currentEx = Win32Native.GetWindowExStyle(hwnd);
                Win32Native.SetWindowExStyle(hwnd, currentEx & ~Win32Native.WS_EX_NOREDIRECTIONBITMAP);
                Win32Native.InvalidateRect(hwnd, IntPtr.Zero, true);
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
            case Win32Native.WM_NCHITTEST:
                // Ensure the host window is strictly input-transparent to all mouse hit-testing.
                return Win32Native.HTTRANSPARENT;

            case Win32Native.WM_MOUSEACTIVATE:
                return Win32Native.MA_NOACTIVATE;

            case Win32Native.WM_ERASEBKGND:
                return new IntPtr(1);

            case Win32Native.WM_SIZE:
                if (_presenter is not null)
                {
                    int w = (int)(lParam.ToInt64() & 0xFFFF);
                    int h = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (w > 0 && h > 0)
                    {
                        _presenter.Resize(w, h);
                        RenderSurface();
                    }
                }
                return IntPtr.Zero;

            case Win32Native.WM_PAINT:
                PaintSurface(hWnd);
                return IntPtr.Zero;

            case WM_REDRAW_DXGI:
                if (_presenter is not null)
                {
                    RenderSurface();
                }
                else
                {
                    Win32Native.InvalidateRect(hWnd, IntPtr.Zero, true);
                }
                return IntPtr.Zero;

            case WM_UPDATE_VIDEO:
                if (_videoPlayer is not null && _presenter is not null)
                {
                    if (!_videoTimerActive)
                    {
                        Win32Native.SetTimer(hWnd, VideoRenderTimerId, VideoRenderIntervalMs, IntPtr.Zero);
                        _videoTimerActive = true;
                    }

                    RenderVideoFrame();
                }
                else if (_videoTimerActive)
                {
                    Win32Native.KillTimer(hWnd, VideoRenderTimerId);
                    _videoTimerActive = false;
                    Win32Native.InvalidateRect(hWnd, IntPtr.Zero, true);
                }
                return IntPtr.Zero;

            case Win32Native.WM_TIMER:
                if ((nuint)wParam == VideoRenderTimerId)
                {
                    RenderVideoFrame();
                }
                return IntPtr.Zero;

            case WM_APPLY_BOUNDS:
                if (_shellContext is not null)
                {
                    Win32Native.RECT clientRect = Win32Native.ScreenRectToClientRect(
                        _shellContext.TargetWorkerWHandle, _screenBounds);
                    Win32Native.SetWindowPos(
                        hWnd,
                        IntPtr.Zero,
                        clientRect.Left,
                        clientRect.Top,
                        clientRect.Width,
                        clientRect.Height,
                        Win32Native.SetWindowPosFlags.SWP_NOZORDER | Win32Native.SetWindowPosFlags.SWP_NOACTIVATE);
                    _presenter?.Resize(clientRect.Width, clientRect.Height);
                    RenderSurface();
                }
                return IntPtr.Zero;

            case WM_REATTACH:
                if (_shellContext is not null)
                {
                    _injector.AttachWindowToWorkerW(hWnd, _shellContext, _screenBounds);
                    _presenter?.Resize(_screenBounds.Width, _screenBounds.Height);
                    RenderSurface();
                }
                return IntPtr.Zero;

            case Win32Native.WM_CLOSE:
                if (_videoTimerActive)
                {
                    Win32Native.KillTimer(hWnd, VideoRenderTimerId);
                    _videoTimerActive = false;
                }

                _presenter?.Dispose();
                _presenter = null;
                Win32Native.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case Win32Native.WM_DESTROY:
                _presenter?.Dispose();
                _presenter = null;
                Win32Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return Win32Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Presents the attached video frame when a repaint is forced (resize, reattach, redraw),
    /// otherwise the static diagnostic fill. Called on the window thread only.
    /// </summary>
    private void RenderSurface()
    {
        if (_presenter is null) return;

        if (_videoPlayer is not null)
        {
            PaintVideoFrame();
            return;
        }

        _presenter.RenderAndPresent(_visualOptions, DrawDiagnosticGrid);
    }

    /// <summary>
    /// Timer path: repaints only when the frame server reports a new decoded frame, so clear/blit/
    /// present cost tracks the media frame rate instead of running at the timer rate. When no new
    /// frame is due the last presented frame stays on screen (flip-model swapchains retain it).
    /// </summary>
    private void RenderVideoFrame()
    {
        IVideoPlayer? player = _videoPlayer;
        if (player is null || !player.AdvanceFrame())
        {
            return;
        }

        PaintVideoFrame();
    }

    /// <summary>
    /// Composites the latest decoded frame over the background fill into the swapchain backbuffer.
    /// The destination rectangle is derived from the frame's native size and the player's fit mode.
    /// </summary>
    private void PaintVideoFrame()
    {
        DxgiSurfacePresenter? presenter = _presenter;
        IVideoPlayer? player = _videoPlayer;
        if (presenter is null || player is null) return;

        HostVisualOptions options = _visualOptions;
        presenter.Render((IntPtr backBuffer, int width, int height) =>
        {
            Win32Native.RECT destination = VideoLayoutMath.ComputeDestinationRect(
                player.NativeWidth,
                player.NativeHeight,
                width,
                height,
                player.FitMode);

            // Full-coverage fits (Fill/Stretch) overwrite every pixel, so the clear is pure waste.
            bool hasLetterboxBars = destination.Left > 0 || destination.Top > 0 ||
                                    destination.Right < width || destination.Bottom < height;
            if (hasLetterboxBars)
            {
                presenter.ClearTexture(backBuffer, options.Red, options.Green, options.Blue);
            }

            player.RenderFrame(backBuffer, destination);
        });
    }

    private void PaintSurface(IntPtr hWnd)
    {
        IntPtr hdc = Win32Native.BeginPaint(hWnd, out Win32Native.PAINTSTRUCT ps);
        try
        {
            if (_presenter is not null)
            {
                RenderSurface();
                return;
            }

            Win32Native.GetClientRect(hWnd, out Win32Native.RECT clientRect);
            var opts = _visualOptions;

            uint bgColor = Win32Native.ToColorRef(opts.Red, opts.Green, opts.Blue);
            IntPtr bgBrush = Win32Native.CreateSolidBrush(bgColor);
            try
            {
                Win32Native.FillRect(hdc, ref clientRect, bgBrush);
            }
            finally
            {
                Win32Native.DeleteObject(bgBrush);
            }

            if (opts.DrawDiagnosticOverlay)
            {
                DrawDiagnosticGrid(hdc, clientRect, opts);
            }
        }
        finally
        {
            Win32Native.EndPaint(hWnd, ref ps);
        }
    }

    private void DrawDiagnosticGrid(IntPtr hdc, Win32Native.RECT rect, HostVisualOptions opts)
    {
        uint gridColor = Win32Native.ToColorRef(
            (byte)Math.Min(255, opts.Red + 24),
            (byte)Math.Min(255, opts.Green + 28),
            (byte)Math.Min(255, opts.Blue + 32));
        IntPtr pen = Win32Native.CreatePen(Win32Native.PS_SOLID, 1, gridColor);
        IntPtr prevPen = Win32Native.SelectObject(hdc, pen);
        try
        {
            const int step = 120;
            for (int x = step; x < rect.Width; x += step)
            {
                Win32Native.MoveToEx(hdc, x, 0, IntPtr.Zero);
                Win32Native.LineTo(hdc, x, rect.Height);
            }
            for (int y = step; y < rect.Height; y += step)
            {
                Win32Native.MoveToEx(hdc, 0, y, IntPtr.Zero);
                Win32Native.LineTo(hdc, rect.Width, y);
            }
        }
        finally
        {
            Win32Native.SelectObject(hdc, prevPen);
            Win32Native.DeleteObject(pen);
        }

        string label = opts.Label ?? "LivePaper • Phase 1 WorkerW Host";
        string contextLine = _shellContext is not null
            ? $"\n{_shellContext.Topology} | WorkerW 0x{_shellContext.TargetWorkerWHandle.ToInt64():X} | Host 0x{_hwnd.ToInt64():X}"
            : string.Empty;
        string text = $"{label}{contextLine}";

        IntPtr font = Win32Native.CreateFont(
            -28, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        IntPtr prevFont = Win32Native.SelectObject(hdc, font);
        Win32Native.SetBkMode(hdc, Win32Native.TRANSPARENT);
        Win32Native.SetTextColor(hdc, Win32Native.ToColorRef(230, 244, 255));
        try
        {
            var textRect = new Win32Native.RECT(
                rect.Left + 40,
                Math.Max(40, rect.Height / 2 - 40),
                rect.Right - 40,
                rect.Bottom - 40);
            Win32Native.DrawText(hdc, text, text.Length, ref textRect, Win32Native.DT_CENTER | Win32Native.DT_WORDBREAK);
        }
        finally
        {
            Win32Native.SelectObject(hdc, prevFont);
            Win32Native.DeleteObject(font);
        }
    }
}
