using LivePaper.Core.Lifecycle;
using LivePaper.Core.Video;

namespace LivePaper.Core.Win32;

/// <summary>
/// One wallpaper host bound to a single display monitor, with its live attachment verification.
/// </summary>
public sealed record MonitorWallpaperSlot(
    DisplayMonitorInfo Monitor,
    WallpaperWindowHost Host,
    DesktopAttachmentVerification Verification);

/// <summary>
/// Outcome of starting video playback on one monitor slot.
/// </summary>
public sealed record MonitorPlaybackResult(
    DisplayMonitorInfo Monitor,
    bool Succeeded,
    string? Error = null);

/// <summary>
/// Coordinates one <see cref="WallpaperWindowHost"/> per active display monitor (Task 2.4).
/// All hosts are parented into the same desktop WorkerW — the WorkerW spans the whole virtual
/// screen — and each host window covers exactly its monitor's bounds with an independent D3D11
/// device and video player, so monitors can play simultaneously or be updated individually.
/// </summary>
public sealed class MultiMonitorWallpaperController : IWallpaperPlayback, IDisposable
{
    private readonly WorkerWInjector _injector;
    private readonly List<MonitorWallpaperSlot> _slots = new();
    private readonly object _sync = new();
    private bool _disposed;

    private string? _currentVideoPath;
    private VideoFitMode _fitMode = VideoFitMode.Fill;

    public MultiMonitorWallpaperController(WorkerWInjector? injector = null)
    {
        _injector = injector ?? new WorkerWInjector();
    }

    /// <summary>Per-monitor hosts in enumeration order (primary first). Empty until <see cref="StartAll"/>.</summary>
    public IReadOnlyList<MonitorWallpaperSlot> Slots
    {
        get { lock (_sync) return _slots.ToList(); }
    }

    public bool IsRunning
    {
        get { lock (_sync) return _slots.Count > 0; }
    }

    /// <summary>Path currently playing on all slots, or null when showing the static fill.</summary>
    public string? CurrentVideoPath => _currentVideoPath;

    public VideoFitMode FitMode
    {
        get => _fitMode;
        set
        {
            _fitMode = value;
            foreach (MonitorWallpaperSlot slot in Slots)
            {
                if (slot.Host.VideoPlayer is { } player)
                {
                    player.FitMode = value;
                }
            }
        }
    }

    /// <summary>
    /// Enumerates active monitors and injects one wallpaper host per monitor, sized to that
    /// monitor's virtual-screen bounds. Rolls back all hosts if any single monitor fails.
    /// </summary>
    public IReadOnlyList<MonitorWallpaperSlot> StartAll(Func<DisplayMonitorInfo, HostVisualOptions>? visualOptionsFactory = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_slots.Count > 0)
            {
                throw new InvalidOperationException("Controller is already running; call StopAll first.");
            }

            IReadOnlyList<DisplayMonitorInfo> monitors = DisplayMonitorHelper.GetMonitors();
            if (monitors.Count == 0)
            {
                throw new InvalidOperationException("No active display monitors were found.");
            }

            try
            {
                foreach (DisplayMonitorInfo monitor in monitors)
                {
                    var host = new WallpaperWindowHost(_injector);
                    HostVisualOptions options = visualOptionsFactory?.Invoke(monitor)
                        ?? DefaultOptionsFor(monitor);

                    DesktopAttachmentVerification verification = host.Start(monitor.Bounds, options);
                    if (!verification.Passed)
                    {
                        host.Dispose();
                        throw new InvalidOperationException(
                            $"Attachment verification failed on {monitor.DeviceName}: {verification.Notes}");
                    }

                    _slots.Add(new MonitorWallpaperSlot(monitor, host, verification));
                }
            }
            catch
            {
                DisposeSlotsCore();
                throw;
            }

            return _slots.ToList();
        }
    }

    /// <summary>
    /// Opens <paramref name="path"/> on every monitor slot with an independent player and starts
    /// playback. A slot that fails to open keeps its static fill; per-slot outcomes are returned.
    /// </summary>
    public IReadOnlyList<MonitorPlaybackResult> PlayVideoEverywhere(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (_sync)
        {
            var results = new List<MonitorPlaybackResult>();

            foreach (MonitorWallpaperSlot slot in _slots)
            {
                try
                {
                    IVideoPlayer player = slot.Host.CreateVideoPlayer();
                    player.FitMode = _fitMode;
                    player.Open(path);
                    slot.Host.SetVideoPlayer(player);
                    player.Play();
                    results.Add(new MonitorPlaybackResult(slot.Monitor, true));
                }
                catch (Exception ex)
                {
                    results.Add(new MonitorPlaybackResult(slot.Monitor, false, ex.Message));
                }
            }

            _currentVideoPath = results.Any(r => r.Succeeded) ? path : null;
            return results;
        }
    }

    /// <summary>Detaches all players (disposing them) and restores the static fill on every monitor.</summary>
    public void StopVideoEverywhere()
    {
        lock (_sync)
        {
            foreach (MonitorWallpaperSlot slot in _slots)
            {
                slot.Host.SetVideoPlayer(null);
            }
            _currentVideoPath = null;
        }
    }

    /// <summary>
    /// Re-enumerates monitors and rebuilds hosts only when the monitor set changed (bounds or names),
    /// resuming the current video afterwards. Returns true when a rebuild occurred.
    /// Intended for <c>WM_DISPLAYCHANGE</c> handling and manual refresh.
    /// </summary>
    public bool RefreshMonitors()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IReadOnlyList<DisplayMonitorInfo> monitors = DisplayMonitorHelper.GetMonitors();

        string? resumePath;
        lock (_sync)
        {
            if (MonitorSetsEqual(_slots.Select(s => s.Monitor).ToList(), monitors))
            {
                return false;
            }

            resumePath = _currentVideoPath;
            DisposeSlotsCore();
        }

        // StartAll/PlayVideoEverywhere take _sync themselves, so rebuild outside the lock above.
        if (monitors.Count > 0)
        {
            StartAll();
            if (resumePath is not null)
            {
                PlayVideoEverywhere(resumePath);
            }
        }

        return true;
    }

    /// <summary>Destroys all hosts and their players, restoring the plain desktop.</summary>
    public void StopAll()
    {
        lock (_sync)
        {
            DisposeSlotsCore();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<PlaybackSlot> GetSlots()
    {
        lock (_sync)
        {
            return _slots
                .Select(s => new PlaybackSlot(s.Monitor.DeviceName, s.Monitor.Bounds, s.Host.VideoPlayer))
                .ToList();
        }
    }

    /// <summary>
    /// Rebuilds every host after Windows Explorer restarts (Task 3.4): the old WorkerW and our child
    /// windows die with explorer.exe, so hosts are re-injected and the current video is resumed.
    /// Returns false when nothing was running or re-injection failed.
    /// </summary>
    public bool RestartWallpapers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string? resumePath;
        lock (_sync)
        {
            if (_slots.Count == 0)
            {
                return false;
            }

            resumePath = _currentVideoPath;
            DisposeSlotsCore();
        }

        try
        {
            StartAll();
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (resumePath is not null && File.Exists(resumePath))
        {
            PlayVideoEverywhere(resumePath);
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAll();
    }

    private void DisposeSlotsCore()
    {
        for (int i = _slots.Count - 1; i >= 0; i--)
        {
            _slots[i].Host.Dispose();
        }
        _slots.Clear();
        _currentVideoPath = null;
    }

    private static bool MonitorSetsEqual(
        IReadOnlyList<DisplayMonitorInfo> current,
        IReadOnlyList<DisplayMonitorInfo> updated)
    {
        if (current.Count != updated.Count)
        {
            return false;
        }

        for (int i = 0; i < current.Count; i++)
        {
            if (current[i].DeviceName != updated[i].DeviceName ||
                !current[i].Bounds.Equals(updated[i].Bounds))
            {
                return false;
            }
        }

        return true;
    }

    private static HostVisualOptions DefaultOptionsFor(DisplayMonitorInfo monitor) => new(
        16, 48, 72,
        true,
        $"LivePaper • {monitor.DeviceName}{(monitor.IsPrimary ? " (Primary)" : string.Empty)}");
}
