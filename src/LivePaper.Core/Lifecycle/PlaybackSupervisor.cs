namespace LivePaper.Core.Lifecycle;

/// <summary>
/// Applies <see cref="PausePolicy"/> decisions to live wallpaper playback (Phase 3). Polls each
/// monitor for a covering fullscreen app, consumes <see cref="PowerStateObserver"/> events for
/// battery/lock/suspend, and pauses or resumes only the players that this supervisor paused itself
/// — a video the user paused by hand is never auto-resumed.
/// </summary>
public sealed class PlaybackSupervisor : IDisposable
{
    private readonly IWallpaperPlayback _playback;
    private readonly PowerStateObserver _observer;
    private readonly bool _ownsObserver;
    private readonly PausePolicy _policy = new();
    private readonly HashSet<string> _pausedByUs = new();
    private readonly object _sync = new();
    private readonly Timer _pollTimer;
    private bool _disposed;

    public event EventHandler? StateChanged;

    public PlaybackSupervisor(IWallpaperPlayback playback, PowerStateObserver? observer = null, int pollIntervalMs = 1000)
    {
        _playback = playback;
        _observer = observer ?? new PowerStateObserver();
        _ownsObserver = observer is null;

        _observer.OnBatteryChanged += (_, onBattery) =>
        {
            _policy.SetOnBattery(onBattery);
            Apply();
        };
        _observer.SessionLockChanged += (_, locked) =>
        {
            _policy.SetSessionLocked(locked);
            Apply();
        };
        _observer.SystemSuspended += (_, _) =>
        {
            _policy.SetSuspended(true);
            Apply();
        };
        _observer.SystemResumed += (_, _) =>
        {
            _policy.SetSuspended(false);
            Apply();
        };

        if (_ownsObserver)
        {
            _observer.Start();
        }

        _pollTimer = new Timer(_ => PollAndApply(), null, pollIntervalMs, pollIntervalMs);
    }

    public PausePolicy Policy => _policy;
    public PowerStateObserver Observer => _observer;

    public PauseReason ReasonFor(string monitorKey) => _policy.ReasonFor(monitorKey);

    public bool IsPausedBySupervisor(string monitorKey)
    {
        lock (_sync) return _pausedByUs.Contains(monitorKey);
    }

    /// <summary>Re-evaluates fullscreen coverage and applies pause/resume immediately.</summary>
    public void RefreshNow() => PollAndApply();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Dispose();
        if (_ownsObserver)
        {
            _observer.Dispose();
        }
    }

    private void PollAndApply()
    {
        if (_disposed) return;

        foreach (PlaybackSlot slot in _playback.GetSlots())
        {
            _policy.SetFullscreenObscured(slot.MonitorKey, FullscreenDetector.IsMonitorObscured(slot.Bounds));
        }

        Apply();
    }

    private void Apply()
    {
        if (_disposed) return;

        bool changed = false;
        lock (_sync)
        {
            foreach (PlaybackSlot slot in _playback.GetSlots())
            {
                Video.IVideoPlayer? player = slot.Player;
                if (player is null)
                {
                    changed |= _pausedByUs.Remove(slot.MonitorKey);
                    continue;
                }

                bool shouldPause = _policy.IsMonitorPaused(slot.MonitorKey);
                if (shouldPause && player.State == Video.VideoPlaybackState.Playing)
                {
                    player.Pause();
                    _pausedByUs.Add(slot.MonitorKey);
                    changed = true;
                }
                else if (!shouldPause && _pausedByUs.Remove(slot.MonitorKey) &&
                         player.State == Video.VideoPlaybackState.Paused)
                {
                    player.Play();
                    changed = true;
                }
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
