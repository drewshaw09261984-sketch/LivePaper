using System.Runtime.InteropServices;

namespace LivePaper.Core.Win32;

/// <summary>
/// Lightweight D3D11 + DXGI flip-model swapchain presenter for <see cref="WallpaperWindowHost"/>.
/// Required on Windows 11 24H2+ / 26H2 where <c>Progman</c> carries <c>WS_EX_NOREDIRECTIONBITMAP</c>
/// and DWM composites child windows only via DXGI/DirectComposition surfaces.
/// </summary>
internal sealed unsafe class DxgiSurfacePresenter : IDisposable
{
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const int D3D_DRIVER_TYPE_WARP = 5;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    private const uint DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;

    // Media Foundation can only bind a device created with video support to its DXGI device manager, so a
    // driver that refuses it degrades to plain rendering instead of dropping to WARP.
    private const uint D3D11_CREATE_DEVICE_VIDEO_SUPPORT = 0x800;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint VideoDecodeDeviceFlags = D3D11_CREATE_DEVICE_VIDEO_SUPPORT | D3D11_CREATE_DEVICE_BGRA_SUPPORT;

    /// <summary>ID3D10Multithread (d3d10.h): Enter(3), Leave(4), SetMultithreadProtected(5).</summary>
    private static readonly Guid IID_ID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    private const int MultithreadSetProtectedSlot = 5;

    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDeviceAndSwapChain(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        int[]? pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        ref DXGI_SWAP_CHAIN_DESC pSwapChainDesc,
        out IntPtr ppSwapChain,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_MODE_DESC
    {
        public uint Width;
        public uint Height;
        public DXGI_RATIONAL RefreshRate;
        public uint Format;
        public uint ScanlineOrdering;
        public uint Scaling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SWAP_CHAIN_DESC
    {
        public DXGI_MODE_DESC BufferDesc;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint BufferUsage;
        public uint BufferCount;
        public IntPtr OutputWindow;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Windowed;
        public uint SwapEffect;
        public uint Flags;
    }

    private IntPtr _swapChain;
    private IntPtr _device;
    private IntPtr _context;
    private int _width;
    private int _height;
    private bool _supportsVideoDecode;
    private bool _disposed;

    private DxgiSurfacePresenter(
        IntPtr swapChain,
        IntPtr device,
        IntPtr context,
        int width,
        int height,
        bool supportsVideoDecode)
    {
        _swapChain = swapChain;
        _device = device;
        _context = context;
        _width = width;
        _height = height;
        _supportsVideoDecode = supportsVideoDecode;
    }

    /// <summary>D3D11 device backing the swapchain. Borrow only — the presenter owns its lifetime.</summary>
    public IntPtr Device => _device;

    public int Width => _width;

    public int Height => _height;

    /// <summary>
    /// True when the device was created with <c>D3D11_CREATE_DEVICE_VIDEO_SUPPORT</c>, which Media Foundation
    /// requires to attach its DXGI device manager for hardware-accelerated decoding.
    /// </summary>
    public bool SupportsVideoDecode => _supportsVideoDecode;

    public static DxgiSurfacePresenter? TryCreate(IntPtr hwnd, int width, int height)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);

        var desc = new DXGI_SWAP_CHAIN_DESC
        {
            BufferDesc = new DXGI_MODE_DESC
            {
                Width = (uint)w,
                Height = (uint)h,
                RefreshRate = new DXGI_RATIONAL { Numerator = 60, Denominator = 1 },
                Format = DXGI_FORMAT_B8G8R8A8_UNORM
            },
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount = 2,
            OutputWindow = hwnd,
            Windowed = true,
            SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD
        };

        (int DriverType, uint Flags)[] attempts =
        {
            (D3D_DRIVER_TYPE_HARDWARE, VideoDecodeDeviceFlags),
            (D3D_DRIVER_TYPE_HARDWARE, 0),
            (D3D_DRIVER_TYPE_WARP, VideoDecodeDeviceFlags),
            (D3D_DRIVER_TYPE_WARP, 0)
        };

        foreach ((int driverType, uint flags) in attempts)
        {
            int hr = D3D11CreateDeviceAndSwapChain(
                IntPtr.Zero, driverType, IntPtr.Zero, flags,
                null, 0, D3D11_SDK_VERSION, ref desc,
                out IntPtr swapChain, out IntPtr device, out _, out IntPtr context);

            if (hr != 0 || swapChain == IntPtr.Zero || device == IntPtr.Zero || context == IntPtr.Zero)
            {
                if (context != IntPtr.Zero) Marshal.Release(context);
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (swapChain != IntPtr.Zero) Marshal.Release(swapChain);
                continue;
            }

            bool supportsVideoDecode = flags == VideoDecodeDeviceFlags;
            if (supportsVideoDecode)
            {
                EnableMultithreadProtection(device);
            }

            return new DxgiSurfacePresenter(swapChain, device, context, w, h, supportsVideoDecode);
        }

        return null;
    }

    /// <summary>
    /// Enables the D3D11 runtime's internal lock so Media Foundation decoder threads can share the device
    /// with the wallpaper render thread without racing on the immediate context.
    /// </summary>
    private static void EnableMultithreadProtection(IntPtr device)
    {
        void** devVt = *(void***)device;
        var queryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)devVt[0];

        Guid iid = IID_ID3D10Multithread;
        IntPtr multithread = IntPtr.Zero;
        if (queryInterface(device, &iid, &multithread) != 0 || multithread == IntPtr.Zero)
        {
            return;
        }

        try
        {
            void** mtVt = *(void***)multithread;
            var setProtected = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)mtVt[MultithreadSetProtectedSlot];
            setProtected(multithread, 1);
        }
        finally
        {
            Marshal.Release(multithread);
        }
    }

    public void Resize(int width, int height)
    {
        if (_disposed || _swapChain == IntPtr.Zero) return;
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        if (w == _width && h == _height) return;

        void** scVt = *(void***)_swapChain;
        var resizeBuffers = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int>)scVt[13];
        int hr = resizeBuffers(_swapChain, 0, (uint)w, (uint)h, 0, 0);
        if (hr == 0)
        {
            _width = w;
            _height = h;
        }
    }

    /// <summary>
    /// Renders <paramref name="options"/> (and optional GDI diagnostic overlay) into an offscreen
    /// 32-bit BGRA DIB section, uploads it to the DXGI flip-model backbuffer, and presents it.
    /// </summary>
    public bool RenderAndPresent(HostVisualOptions options, Action<IntPtr, Win32Native.RECT, HostVisualOptions>? drawOverlay)
    {
        if (!TryGetBackBuffer(out IntPtr backBuffer))
        {
            return false;
        }

        try
        {
            if (!options.DrawDiagnosticOverlay || drawOverlay is null)
            {
                ClearTexture(backBuffer, options.Red, options.Green, options.Blue);
                return Present();
            }

            if (UploadDibAndPresent(backBuffer, options, drawOverlay))
            {
                return true;
            }

            ClearTexture(backBuffer, options.Red, options.Green, options.Blue);
            return Present();
        }
        finally
        {
            Marshal.Release(backBuffer);
        }
    }

    /// <summary>
    /// Acquires the current backbuffer, hands it to <paramref name="render"/> together with the surface
    /// dimensions, then presents and releases it. This is the entry point for externally produced frames
    /// (video) that need to be composited without the caller knowing DXGI details.
    /// </summary>
    public bool Render(Action<IntPtr, int, int> render)
    {
        if (!TryGetBackBuffer(out IntPtr backBuffer))
        {
            return false;
        }

        try
        {
            render(backBuffer, _width, _height);
            return Present();
        }
        finally
        {
            Marshal.Release(backBuffer);
        }
    }

    /// <summary>Clears <paramref name="texture"/> to a solid color (letterbox/pillarbox bars).</summary>
    public void ClearTexture(IntPtr texture, byte red, byte green, byte blue)
    {
        if (_disposed || _device == IntPtr.Zero || texture == IntPtr.Zero) return;

        void** devVt = *(void***)_device;
        var createRtv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)devVt[9];
        IntPtr rtv = IntPtr.Zero;
        if (createRtv(_device, texture, IntPtr.Zero, &rtv) != 0 || rtv == IntPtr.Zero) return;

        try
        {
            void** ctxVt = *(void***)_context;
            var omSet = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)ctxVt[33];
            var clearRtv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)ctxVt[50];
            float* color = stackalloc float[4]
            {
                red / 255f,
                green / 255f,
                blue / 255f,
                1.0f
            };
            omSet(_context, 1, &rtv, IntPtr.Zero);
            clearRtv(_context, rtv, color);
        }
        finally
        {
            Marshal.Release(rtv);
        }
    }

    private bool TryGetBackBuffer(out IntPtr backBuffer)
    {
        backBuffer = IntPtr.Zero;
        if (_disposed || _swapChain == IntPtr.Zero) return false;

        void** scVt = *(void***)_swapChain;
        var getBuffer = (delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)scVt[9];

        Guid iidTex2D = IID_ID3D11Texture2D;
        IntPtr buffer = IntPtr.Zero;
        if (getBuffer(_swapChain, 0, &iidTex2D, &buffer) != 0 || buffer == IntPtr.Zero)
        {
            return false;
        }

        backBuffer = buffer;
        return true;
    }

    private bool Present()
    {
        void** scVt = *(void***)_swapChain;
        var present = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)scVt[8];
        return present(_swapChain, 1, 0) == 0;
    }

    private bool UploadDibAndPresent(
        IntPtr backBuffer,
        HostVisualOptions options,
        Action<IntPtr, Win32Native.RECT, HostVisualOptions> drawOverlay)
    {
        IntPtr memDc = Win32Native.CreateCompatibleDC(IntPtr.Zero);
        if (memDc == IntPtr.Zero) return false;

        var bmi = new Win32Native.BITMAPINFO
        {
            bmiHeader = new Win32Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                biWidth = _width,
                biHeight = -_height, // Top-down DIB matching DXGI texture row order
                biPlanes = 1,
                biBitCount = 32
            }
        };

        IntPtr dib = Win32Native.CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            Win32Native.DeleteDC(memDc);
            return false;
        }

        IntPtr prevBmp = Win32Native.SelectObject(memDc, dib);
        try
        {
            var rect = new Win32Native.RECT(0, 0, _width, _height);
            IntPtr bgBrush = Win32Native.CreateSolidBrush(Win32Native.ToColorRef(options.Red, options.Green, options.Blue));
            try
            {
                Win32Native.FillRect(memDc, ref rect, bgBrush);
            }
            finally
            {
                Win32Native.DeleteObject(bgBrush);
            }

            drawOverlay(memDc, rect, options);

            // Force opaque alpha (0xFF) across all pixels since GDI primitives zero alpha byte.
            uint* px = (uint*)bits.ToPointer();
            int count = _width * _height;
            for (int i = 0; i < count; i++)
            {
                px[i] |= 0xFF000000;
            }

            void** ctxVt = *(void***)_context;
            var updateSubresource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr, uint, uint, void>)ctxVt[48];
            updateSubresource(_context, backBuffer, 0, IntPtr.Zero, bits, (uint)(_width * 4), 0);

            return Present();
        }
        finally
        {
            Win32Native.SelectObject(memDc, prevBmp);
            Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_context != IntPtr.Zero)
        {
            Marshal.Release(_context);
            _context = IntPtr.Zero;
        }
        if (_device != IntPtr.Zero)
        {
            Marshal.Release(_device);
            _device = IntPtr.Zero;
        }
        if (_swapChain != IntPtr.Zero)
        {
            Marshal.Release(_swapChain);
            _swapChain = IntPtr.Zero;
        }
    }
}
