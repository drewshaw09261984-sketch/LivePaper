using System.Runtime.InteropServices;
using LivePaper.Core.Win32;

namespace LivePaper.Core.Video;

/// <summary>
/// Hand-written Media Foundation P/Invoke and COM vtable bindings backing
/// <see cref="MediaEngineVideoPlayer"/>. Vtable slot indices and GUID literals are transcribed from the
/// Windows SDK headers (<c>mfobjects.h</c>, <c>mfmediaengine.h</c>, <c>mfapi.h</c>) so the calls land on
/// the right slots instead of relying on guessed offsets.
/// </summary>
internal static unsafe class MediaFoundationNative
{
    public const uint MF_VERSION = 0x00020070;   // (MF_SDK_VERSION 0x0002 << 16) | MF_API_VERSION 0x0070
    public const uint MFSTARTUP_FULL = 0;
    public const uint CLSCTX_INPROC_SERVER = 0x1;

    public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    public static readonly Guid CLSID_MFMediaEngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");
    public static readonly Guid IID_IMFMediaEngineClassFactory = new("4d645ace-26aa-4688-9be1-df3516990b93");
    public static readonly Guid IID_IMFMediaEngine = new("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93");

    // Media engine creation attributes.
    public static readonly Guid MF_MEDIA_ENGINE_CALLBACK = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    public static readonly Guid MF_MEDIA_ENGINE_DXGI_MANAGER = new("065702da-1094-486d-8617-ee7cc4ee4648");
    public static readonly Guid MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT = new("5066893c-8cf9-42bc-8b8a-472212e52726");

    // MF_MEDIA_ENGINE_CREATEFLAGS
    public const uint CreateFlagAudioOnly = 0x1;
    public const uint CreateFlagForceMute = 0x4;
    public const uint CreateFlagRealTimeMode = 0x8;

    // MF_MEDIA_ENGINE_EVENT
    public const uint EventError = 5;
    public const uint EventPlay = 8;
    public const uint EventPause = 9;
    public const uint EventLoadedMetadata = 10;
    public const uint EventCanPlay = 14;
    public const uint EventEnded = 19;
    public const uint EventFirstFrameReady = 1009;

    // IMFAttributes slots (mfobjects.h).
    private const int SlotAttributesGetUINT32 = 7;
    private const int SlotAttributesSetUINT32 = 21;
    private const int SlotAttributesSetUnknown = 27;

    // IMFDXGIDeviceManager slots: CloseDeviceHandle(3), GetVideoService(4), LockDevice(5),
    // OpenDeviceHandle(6), ResetDevice(7), TestDevice(8), UnlockDevice(9).
    private const int SlotDxgiResetDevice = 7;

    // IMFMediaEngineClassFactory slots: CreateInstance(3), CreateTimeRange(4), CreateError(5).
    private const int SlotFactoryCreateInstance = 3;

    // IMFMediaEngine slots (mfmediaengine.h).
    private const int SlotSetSource = 6;
    private const int SlotLoad = 12;
    private const int SlotGetReadyState = 14;
    private const int SlotGetCurrentTime = 16;
    private const int SlotSetCurrentTime = 17;
    private const int SlotGetDuration = 19;
    private const int SlotIsPaused = 20;
    private const int SlotSetPlaybackRate = 24;
    private const int SlotSetAutoPlay = 29;
    private const int SlotSetLoop = 31;
    private const int SlotPlay = 32;
    private const int SlotPause = 33;
    private const int SlotSetMuted = 35;
    private const int SlotSetVolume = 37;
    private const int SlotHasVideo = 38;
    private const int SlotHasAudio = 39;
    private const int SlotGetNativeVideoSize = 40;
    private const int SlotShutdown = 42;
    private const int SlotTransferVideoFrame = 43;
    private const int SlotOnVideoStreamTick = 44;

    /// <summary>Source rectangle for <c>TransferVideoFrame</c> in normalized 0.0-1.0 coordinates.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MFVideoNormalizedRect
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFARGB
    {
        public byte Blue;
        public byte Green;
        public byte Red;
        public byte Alpha;
    }

    [DllImport("mfplat.dll")]
    public static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    public static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IntPtr deviceManager);

    [DllImport("ole32.dll")]
    public static extern int CoCreateInstance(ref Guid rclsid, IntPtr outer, uint clsContext, ref Guid riid, out IntPtr ppv);

    public static int AttributesSetUINT32(IntPtr attributes, Guid key, uint value)
    {
        void** vt = *(void***)attributes;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vt[SlotAttributesSetUINT32];
        Guid k = key;
        return fn(attributes, &k, value);
    }

    public static int AttributesSetUnknown(IntPtr attributes, Guid key, IntPtr value)
    {
        void** vt = *(void***)attributes;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)vt[SlotAttributesSetUnknown];
        Guid k = key;
        return fn(attributes, &k, value);
    }

    public static int AttributesGetUINT32(IntPtr attributes, Guid key, out uint value)
    {
        void** vt = *(void***)attributes;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vt[SlotAttributesGetUINT32];
        Guid k = key;
        uint v = 0;
        int hr = fn(attributes, &k, &v);
        value = v;
        return hr;
    }

    public static int DxgiDeviceManagerReset(IntPtr deviceManager, IntPtr device, uint resetToken)
    {
        void** vt = *(void***)deviceManager;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)vt[SlotDxgiResetDevice];
        return fn(deviceManager, device, resetToken);
    }

    public static int FactoryCreateInstance(IntPtr factory, uint flags, IntPtr attributes, out IntPtr engine)
    {
        void** vt = *(void***)factory;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)vt[SlotFactoryCreateInstance];
        IntPtr created = IntPtr.Zero;
        int hr = fn(factory, flags, attributes, &created);
        engine = hr == 0 ? created : IntPtr.Zero;
        return hr;
    }

    public static int EngineSetSource(IntPtr engine, string url)
    {
        IntPtr bstr = Marshal.StringToBSTR(url);
        try
        {
            return CallWithPointer(engine, SlotSetSource, bstr);
        }
        finally
        {
            Marshal.FreeBSTR(bstr);
        }
    }

    public static int EngineLoad(IntPtr engine) => CallVoid(engine, SlotLoad);
    public static int EnginePlay(IntPtr engine) => CallVoid(engine, SlotPlay);
    public static int EnginePause(IntPtr engine) => CallVoid(engine, SlotPause);
    public static int EngineShutdown(IntPtr engine) => CallVoid(engine, SlotShutdown);
    public static int EngineSetLoop(IntPtr engine, bool loop) => CallBool(engine, SlotSetLoop, loop);
    public static int EngineSetAutoPlay(IntPtr engine, bool autoPlay) => CallBool(engine, SlotSetAutoPlay, autoPlay);
    public static int EngineSetMuted(IntPtr engine, bool muted) => CallBool(engine, SlotSetMuted, muted);
    public static int EngineSetVolume(IntPtr engine, double volume) => CallDouble(engine, SlotSetVolume, volume);
    public static int EngineSetPlaybackRate(IntPtr engine, double rate) => CallDouble(engine, SlotSetPlaybackRate, rate);
    public static int EngineSetCurrentTime(IntPtr engine, double seconds) => CallDouble(engine, SlotSetCurrentTime, seconds);

    public static ushort EngineGetReadyState(IntPtr engine)
    {
        void** vt = *(void***)engine;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, ushort>)vt[SlotGetReadyState];
        return fn(engine);
    }

    public static double EngineGetCurrentTime(IntPtr engine) => CallReturnsDouble(engine, SlotGetCurrentTime);
    public static double EngineGetDuration(IntPtr engine) => CallReturnsDouble(engine, SlotGetDuration);
    public static bool EngineIsPaused(IntPtr engine) => CallReturnsBool(engine, SlotIsPaused);
    public static bool EngineHasVideo(IntPtr engine) => CallReturnsBool(engine, SlotHasVideo);
    public static bool EngineHasAudio(IntPtr engine) => CallReturnsBool(engine, SlotHasAudio);

    public static bool EngineGetNativeVideoSize(IntPtr engine, out int width, out int height)
    {
        width = 0;
        height = 0;

        void** vt = *(void***)engine;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)vt[SlotGetNativeVideoSize];
        uint w = 0;
        uint h = 0;
        if (fn(engine, &w, &h) != 0)
        {
            return false;
        }

        width = (int)w;
        height = (int)h;
        return true;
    }

    /// <summary>
    /// Transfers the latest decoded frame into <paramref name="destinationTexture"/> (an ID3D11Texture2D).
    /// A null source rectangle means "the whole frame"; the decoder scales and clips to the destination.
    /// </summary>
    public static int EngineTransferVideoFrame(
        IntPtr engine,
        IntPtr destinationTexture,
        Win32Native.RECT destinationRect,
        MFARGB borderColor)
    {
        void** vt = *(void***)engine;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, MFVideoNormalizedRect*, Win32Native.RECT*, MFARGB*, int>)
            vt[SlotTransferVideoFrame];

        Win32Native.RECT dst = destinationRect;
        MFARGB border = borderColor;
        return fn(engine, destinationTexture, null, &dst, &border);
    }

    /// <summary>
    /// Frame-server tick (<c>IMFMediaEngine::OnVideoStreamTick</c>, mfmediaengine.h vtable slot 44).
    /// When the engine renders headlessly into a DXGI surface via <see cref="EngineTransferVideoFrame"/>
    /// (no output HWND), the application owns the presentation clock: each tick advances it and reports
    /// whether a newly decoded frame is available. Returns <c>S_OK</c> when a new frame is ready to
    /// transfer, <c>S_FALSE</c> when the current frame should be held. Without this the clock never
    /// advances and only the first frame is ever served.
    /// </summary>
    public static int EngineVideoStreamTick(IntPtr engine, out long presentationTime)
    {
        void** vt = *(void***)engine;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, long*, int>)vt[SlotOnVideoStreamTick];
        long pts = 0;
        int hr = fn(engine, &pts);
        presentationTime = pts;
        return hr;
    }

    private static int CallVoid(IntPtr obj, int slot)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vt[slot];
        return fn(obj);
    }

    private static int CallWithPointer(IntPtr obj, int slot, IntPtr arg)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vt[slot];
        return fn(obj, arg);
    }

    private static int CallBool(IntPtr obj, int slot, bool value)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)vt[slot];
        return fn(obj, value ? 1 : 0);
    }

    private static int CallDouble(IntPtr obj, int slot, double value)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, double, int>)vt[slot];
        return fn(obj, value);
    }

    private static bool CallReturnsBool(IntPtr obj, int slot)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vt[slot];
        return fn(obj) != 0;
    }

    private static double CallReturnsDouble(IntPtr obj, int slot)
    {
        void** vt = *(void***)obj;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, double>)vt[slot];
        return fn(obj);
    }
}
