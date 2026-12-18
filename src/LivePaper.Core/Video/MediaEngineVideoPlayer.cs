using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LivePaper.Core.Win32;

namespace LivePaper.Core.Video;

/// <summary>
/// <see cref="IVideoPlayer"/> implementation built on Media Foundation's <c>IMFMediaEngine</c>.
/// Decoding is hardware accelerated (D3D11VA) against the caller-owned D3D11 device, and frames are
/// transferred directly into the wallpaper swapchain backbuffer — there is no intermediate HWND, so the
/// video composites correctly behind desktop icons on Windows 11 24H2+ <c>WS_EX_NOREDIRECTIONBITMAP</c> shells.
/// </summary>
public sealed class MediaEngineVideoPlayer : IVideoPlayer
{
    private static readonly object StartupSync = new();
    private static int _startupCount;

    private readonly IntPtr _device;
    private readonly object _sync = new();
    private readonly object _operationSync = new();
    private readonly EngineNotify _notify;
    private readonly ConcurrentQueue<(uint MediaEvent, ulong Param1, uint Param2)> _eventQueue = new();
    private readonly AutoResetEvent _eventSignal = new(false);
    private readonly Thread _eventDispatchThread;
    private volatile bool _eventShutdown;

    private IntPtr _factory;
    private IntPtr _engine;
    private IntPtr _attributes;
    private IntPtr _dxgiManager;
    private uint _dxgiResetToken;
    private bool _mfStarted;

    private volatile VideoPlaybackState _state = VideoPlaybackState.Unloaded;
    private string? _sourcePath;
    private int _nativeWidth;
    private int _nativeHeight;
    private bool _playWhenReady;
    private bool _disposed;

    private bool _loop = true;
    private bool _muted = true;
    private double _volume;
    private double _rate = 1.0;
    private VideoFitMode _fitMode = VideoFitMode.Fill;

    /// <summary>
    /// Creates a player bound to <paramref name="d3d11Device"/>. The device must have been created with
    /// <c>D3D11_CREATE_DEVICE_VIDEO_SUPPORT</c>; the player borrows it and never releases it.
    /// </summary>
    public MediaEngineVideoPlayer(IntPtr d3d11Device)
    {
        if (d3d11Device == IntPtr.Zero)
        {
            throw new ArgumentException("A valid D3D11 device pointer is required.", nameof(d3d11Device));
        }

        _device = d3d11Device;
        _notify = new EngineNotify(this);
        _eventDispatchThread = new Thread(RunEventDispatchLoop)
        {
            IsBackground = true,
            Name = "LivePaper.MediaEngineEvents"
        };
        _eventDispatchThread.Start();
    }

    public VideoPlaybackState State => _state;
    public string? SourcePath => _sourcePath;
    public bool HasVideo => _engine != IntPtr.Zero && MediaFoundationNative.EngineHasVideo(_engine);
    public bool HasAudio => _engine != IntPtr.Zero && MediaFoundationNative.EngineHasAudio(_engine);
    public int NativeWidth => _nativeWidth;
    public int NativeHeight => _nativeHeight;

    public TimeSpan Duration => _engine == IntPtr.Zero
        ? TimeSpan.Zero
        : SecondsToTimeSpan(MediaFoundationNative.EngineGetDuration(_engine));

    public TimeSpan Position => _engine == IntPtr.Zero
        ? TimeSpan.Zero
        : SecondsToTimeSpan(MediaFoundationNative.EngineGetCurrentTime(_engine));

    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            if (_engine != IntPtr.Zero) MediaFoundationNative.EngineSetLoop(_engine, value);
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (_engine != IntPtr.Zero) MediaFoundationNative.EngineSetMuted(_engine, value);
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            if (_engine != IntPtr.Zero) MediaFoundationNative.EngineSetVolume(_engine, _volume);
        }
    }

    public double PlaybackRate
    {
        get => _rate;
        set
        {
            _rate = value <= 0 ? 1.0 : value;
            if (_engine != IntPtr.Zero) MediaFoundationNative.EngineSetPlaybackRate(_engine, _rate);
        }
    }

    public VideoFitMode FitMode
    {
        get => _fitMode;
        set => _fitMode = value;
    }

    public event EventHandler? MediaOpened;
    public event EventHandler? MediaEnded;
    public event EventHandler<VideoPlaybackError>? MediaFailed;

    /// <inheritdoc />
    /// <remarks>
    /// Loading is asynchronous: <see cref="State"/> becomes <see cref="VideoPlaybackState.Loading"/> immediately
    /// and <see cref="MediaOpened"/> fires once metadata and the first frame are available. A <see cref="Play"/>
    /// issued before then is queued and applied automatically.
    /// </remarks>
    public void Open(string filePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Video file not found.", fullPath);
        }

        string url = new Uri(fullPath).AbsoluteUri;

        lock (_operationSync)
        {
            IntPtr engine;
            lock (_sync)
            {
                ReleaseEngine();
                EnsureMediaFoundationStarted();
                CreateEngine();
                engine = _engine;

                _sourcePath = fullPath;
                _nativeWidth = 0;
                _nativeHeight = 0;
                _state = VideoPlaybackState.Loading;
            }

            // IMFMediaEngine callbacks can synchronously re-enter the callback interface while SetSource/Load
            // is processed. Native calls must remain outside _sync so event dispatch can update player state.
            int hr = MediaFoundationNative.EngineSetSource(engine, url);
            if (hr != 0)
            {
                lock (_sync)
                {
                    ReportFailure($"IMFMediaEngine::SetSource failed (0x{hr:X8}).", hr);
                }
                return;
            }

            hr = MediaFoundationNative.EngineLoad(engine);
            if (hr != 0)
            {
                lock (_sync)
                {
                    ReportFailure($"IMFMediaEngine::Load failed (0x{hr:X8}).", hr);
                }
            }
        }
    }

    public void Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_engine == IntPtr.Zero)
            {
                return;
            }

            if (_state == VideoPlaybackState.Loading)
            {
                _playWhenReady = true;
                return;
            }

            int hr = MediaFoundationNative.EnginePlay(_engine);
            if (hr != 0)
            {
                ReportFailure($"IMFMediaEngine::Play failed (0x{hr:X8}).", hr);
                return;
            }

            _playWhenReady = false;
            _state = VideoPlaybackState.Playing;
        }
    }

    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_engine == IntPtr.Zero)
            {
                return;
            }

            _playWhenReady = false;
            int hr = MediaFoundationNative.EnginePause(_engine);
            if (hr != 0)
            {
                ReportFailure($"IMFMediaEngine::Pause failed (0x{hr:X8}).", hr);
                return;
            }

            _state = VideoPlaybackState.Paused;
        }
    }

    public void Seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_engine == IntPtr.Zero || position < TimeSpan.Zero)
            {
                return;
            }

            MediaFoundationNative.EngineSetCurrentTime(_engine, position.TotalSeconds);
        }
    }

    public void Stop()
    {
        lock (_operationSync)
        {
            lock (_sync)
            {
                _playWhenReady = false;
                ReleaseEngine();
                _sourcePath = null;
                _nativeWidth = 0;
                _nativeHeight = 0;
                _state = VideoPlaybackState.Unloaded;
            }
        }
    }

    /// <inheritdoc />
    public bool AdvanceFrame()
    {
        if (_disposed || _state != VideoPlaybackState.Playing)
        {
            return false;
        }

        lock (_sync)
        {
            if (_engine == IntPtr.Zero)
            {
                return false;
            }

            // Frame-server mode: the tick owns the presentation clock and reports whether a newly
            // decoded frame is due. Presenters repaint only on true, so GPU work tracks media rate.
            return MediaFoundationNative.EngineVideoStreamTick(_engine, out _) == 0;
        }
    }

    /// <inheritdoc />
    public bool RenderFrame(IntPtr destinationTexture, Win32Native.RECT destinationRect)
    {
        if (_disposed || destinationTexture == IntPtr.Zero)
        {
            return false;
        }

        // A paused engine keeps its last decoded frame transferable, which is what the wallpaper needs
        // when auto-pause kicks in without blanking the desktop.
        if (_state != VideoPlaybackState.Playing && _state != VideoPlaybackState.Paused)
        {
            return false;
        }

        lock (_sync)
        {
            if (_engine == IntPtr.Zero)
            {
                return false;
            }

            var border = new MediaFoundationNative.MFARGB { Blue = 0, Green = 0, Red = 0, Alpha = 255 };
            return MediaFoundationNative.EngineTransferVideoFrame(_engine, destinationTexture, destinationRect, border) == 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_operationSync)
        {
            lock (_sync)
            {
                _disposed = true;
                ReleaseEngine();
                _sourcePath = null;
                _state = VideoPlaybackState.Unloaded;
            }
        }

        _eventShutdown = true;
        _eventSignal.Set();
        if (_eventDispatchThread.Join(TimeSpan.FromSeconds(2)))
        {
            // Only safe to dispose once the dispatch thread can no longer call Set().
            _eventSignal.Dispose();
        }

        lock (StartupSync)
        {
            if (_mfStarted)
            {
                _mfStarted = false;
                if (_startupCount > 0)
                {
                    _startupCount--;
                }

                if (_startupCount == 0)
                {
                    MediaFoundationNative.MFShutdown();
                }
            }
        }
    }

    private static TimeSpan SecondsToTimeSpan(double seconds) =>
        double.IsFinite(seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    private void EnsureMediaFoundationStarted()
    {
        lock (StartupSync)
        {
            if (_mfStarted)
            {
                return;
            }

            if (_startupCount == 0)
            {
                int hr = MediaFoundationNative.MFStartup(
                    MediaFoundationNative.MF_VERSION,
                    MediaFoundationNative.MFSTARTUP_FULL);
                if (hr != 0)
                {
                    throw new InvalidOperationException($"MFStartup failed (0x{hr:X8}).");
                }
            }

            _startupCount++;
            _mfStarted = true;
        }
    }

    private void CreateEngine()
    {
        int hr = MediaFoundationNative.MFCreateDXGIDeviceManager(out _dxgiResetToken, out _dxgiManager);
        if (hr != 0 || _dxgiManager == IntPtr.Zero)
        {
            throw new InvalidOperationException($"MFCreateDXGIDeviceManager failed (0x{hr:X8}).");
        }

        hr = MediaFoundationNative.DxgiDeviceManagerReset(_dxgiManager, _device, _dxgiResetToken);
        if (hr != 0)
        {
            throw new InvalidOperationException(
                $"IMFDXGIDeviceManager::ResetDevice failed (0x{hr:X8}). " +
                "The D3D11 device must be created with D3D11_CREATE_DEVICE_VIDEO_SUPPORT.");
        }

        hr = MediaFoundationNative.MFCreateAttributes(out _attributes, 3);
        if (hr != 0 || _attributes == IntPtr.Zero)
        {
            throw new InvalidOperationException($"MFCreateAttributes failed (0x{hr:X8}).");
        }

        MediaFoundationNative.AttributesSetUnknown(
            _attributes,
            MediaFoundationNative.MF_MEDIA_ENGINE_DXGI_MANAGER,
            _dxgiManager);

        MediaFoundationNative.AttributesSetUINT32(
            _attributes,
            MediaFoundationNative.MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT,
            MediaFoundationNative.DXGI_FORMAT_B8G8R8A8_UNORM);

        // The engine holds this CCW for its lifetime, so _notify must stay reachable from this instance.
        IntPtr notifyUnknown = Marshal.GetIUnknownForObject(_notify);
        try
        {
            hr = MediaFoundationNative.AttributesSetUnknown(
                _attributes,
                MediaFoundationNative.MF_MEDIA_ENGINE_CALLBACK,
                notifyUnknown);
        }
        finally
        {
            Marshal.Release(notifyUnknown);
        }

        if (hr != 0)
        {
            throw new InvalidOperationException($"Setting MF_MEDIA_ENGINE_CALLBACK failed (0x{hr:X8}).");
        }

        Guid clsid = MediaFoundationNative.CLSID_MFMediaEngineClassFactory;
        Guid iid = MediaFoundationNative.IID_IMFMediaEngineClassFactory;
        hr = MediaFoundationNative.CoCreateInstance(
            ref clsid,
            IntPtr.Zero,
            MediaFoundationNative.CLSCTX_INPROC_SERVER,
            ref iid,
            out _factory);
        if (hr != 0 || _factory == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CoCreateInstance(MFMediaEngineClassFactory) failed (0x{hr:X8}).");
        }

        hr = MediaFoundationNative.FactoryCreateInstance(_factory, 0, _attributes, out _engine);
        if (hr != 0 || _engine == IntPtr.Zero)
        {
            throw new InvalidOperationException($"IMFMediaEngineClassFactory::CreateInstance failed (0x{hr:X8}).");
        }

        MediaFoundationNative.EngineSetAutoPlay(_engine, false);
        MediaFoundationNative.EngineSetLoop(_engine, _loop);
        MediaFoundationNative.EngineSetMuted(_engine, _muted);
        MediaFoundationNative.EngineSetVolume(_engine, _volume);
        MediaFoundationNative.EngineSetPlaybackRate(_engine, _rate);
    }

    private void ReleaseEngine()
    {
        if (_engine != IntPtr.Zero)
        {
            // Shutdown invalidates the engine object, so it must be re-created for the next source.
            MediaFoundationNative.EngineShutdown(_engine);
            Marshal.Release(_engine);
            _engine = IntPtr.Zero;
        }

        if (_attributes != IntPtr.Zero)
        {
            Marshal.Release(_attributes);
            _attributes = IntPtr.Zero;
        }

        if (_dxgiManager != IntPtr.Zero)
        {
            Marshal.Release(_dxgiManager);
            _dxgiManager = IntPtr.Zero;
        }

        if (_factory != IntPtr.Zero)
        {
            Marshal.Release(_factory);
            _factory = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Called on Media Foundation's callback thread. It must never block: engine calls made while
    /// <c>_sync</c> is held (<c>Load</c>, <c>Shutdown</c>, <c>TransferVideoFrame</c>) can synchronously
    /// wait for a pending <c>EventNotify</c> to return, so touching <c>_sync</c> here deadlocks.
    /// Events are queued for <see cref="RunEventDispatchLoop"/> instead.
    /// </summary>
    private void EnqueueEngineEvent(uint mediaEvent, UIntPtr param1, uint param2)
    {
        _eventQueue.Enqueue((mediaEvent, param1.ToUInt64(), param2));
        _eventSignal.Set();
    }

    private void RunEventDispatchLoop()
    {
        while (true)
        {
            _eventSignal.WaitOne();
            while (_eventQueue.TryDequeue(out (uint MediaEvent, ulong Param1, uint Param2) evt))
            {
                ProcessEngineEvent(evt.MediaEvent, evt.Param1, evt.Param2);
            }

            if (_eventShutdown && _eventQueue.IsEmpty)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Handles a queued engine event on the dispatch thread, then raises the managed events
    /// outside <c>_sync</c> so subscriber code cannot deadlock against playback calls.
    /// </summary>
    private void ProcessEngineEvent(uint mediaEvent, ulong param1, uint param2)
    {
        EventHandler? opened = null;
        EventHandler? ended = null;
        VideoPlaybackError? error = null;

        lock (_sync)
        {
            if (_engine == IntPtr.Zero || _disposed)
            {
                return;
            }

            switch (mediaEvent)
            {
                case MediaFoundationNative.EventLoadedMetadata:
                case MediaFoundationNative.EventCanPlay:
                    if (MediaFoundationNative.EngineGetNativeVideoSize(_engine, out int width, out int height))
                    {
                        _nativeWidth = width;
                        _nativeHeight = height;
                    }

                    if (_state == VideoPlaybackState.Loading)
                    {
                        _state = VideoPlaybackState.Paused;
                        opened = MediaOpened;

                        if (_playWhenReady)
                        {
                            _playWhenReady = false;
                            if (MediaFoundationNative.EnginePlay(_engine) == 0)
                            {
                                _state = VideoPlaybackState.Playing;
                            }
                        }
                    }
                    break;

                case MediaFoundationNative.EventFirstFrameReady:
                    if (_state == VideoPlaybackState.Loading)
                    {
                        _state = VideoPlaybackState.Paused;
                        opened = MediaOpened;
                    }
                    break;

                case MediaFoundationNative.EventPlay:
                    _state = VideoPlaybackState.Playing;
                    break;

                case MediaFoundationNative.EventPause:
                    if (_state == VideoPlaybackState.Playing)
                    {
                        _state = VideoPlaybackState.Paused;
                    }
                    break;

                case MediaFoundationNative.EventEnded:
                    if (!_loop)
                    {
                        _state = VideoPlaybackState.Ended;
                        ended = MediaEnded;
                    }
                    break;

                case MediaFoundationNative.EventError:
                    int hresult = unchecked((int)param1);
                    _state = VideoPlaybackState.Faulted;
                    error = new VideoPlaybackError(
                        $"Media engine error 0x{param2:X8} (HRESULT 0x{hresult:X8}).",
                        hresult);
                    break;
            }
        }

        opened?.Invoke(this, EventArgs.Empty);
        ended?.Invoke(this, EventArgs.Empty);
        if (error is not null)
        {
            MediaFailed?.Invoke(this, error);
        }
    }

    /// <summary>Must be called with <c>_sync</c> held.</summary>
    private void ReportFailure(string message, int hresult)
    {
        _state = VideoPlaybackState.Faulted;
        MediaFailed?.Invoke(this, new VideoPlaybackError(message, hresult));
    }

    /// <summary>CCW handed to <c>MF_MEDIA_ENGINE_CALLBACK</c>; native code calls back through it.</summary>
    private sealed class EngineNotify(MediaEngineVideoPlayer owner) : IMediaEngineNotify
    {
        public int EventNotify(uint mediaEvent, UIntPtr param1, uint param2)
        {
            owner.EnqueueEngineEvent(mediaEvent, param1, param2);
            return 0;
        }
    }
}

/// <summary>IMFMediaEngineNotify (mfmediaengine.h).</summary>
[ComVisible(true)]
[ComImport]
[Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMediaEngineNotify
{
    [PreserveSig]
    int EventNotify(uint mediaEvent, UIntPtr param1, uint param2);
}
