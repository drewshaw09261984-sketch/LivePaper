namespace LivePaper.Core.Lifecycle;

/// <summary>Why playback is currently being held back.</summary>
[Flags]
public enum PauseReason
{
    None = 0,
    /// <summary>A foreground app fully covers the monitor.</summary>
    Fullscreen = 1,
    /// <summary>The machine switched to battery power.</summary>
    Battery = 2,
    /// <summary>The workstation is locked.</summary>
    SessionLocked = 4,
    /// <summary>The system is sleeping / has not finished resuming.</summary>
    Suspended = 8
}

/// <summary>
/// Pure pause/resume decision state machine (Phase 3). Inputs are system signals; outputs say,
/// per monitor, whether playback should be held and why. Global reasons (battery, lock, suspend)
/// pause every monitor; fullscreen pauses only the monitor it obscures. Kept Win32-free so the
/// policy is unit-testable; <see cref="PlaybackSupervisor"/> feeds it real signals.
/// </summary>
public sealed class PausePolicy
{
    private readonly Dictionary<string, bool> _fullscreenObscured = new();
    private bool _onBattery;
    private bool _sessionLocked;
    private bool _suspended;

    /// <summary>Pause when a fullscreen app covers a monitor (default on).</summary>
    public bool PauseOnFullscreen { get; set; } = true;

    /// <summary>Pause everywhere when running on battery (default on).</summary>
    public bool PauseOnBattery { get; set; } = true;

    public bool IsOnBattery => _onBattery;
    public bool IsSessionLocked => _sessionLocked;
    public bool IsSuspended => _suspended;

    public void SetFullscreenObscured(string monitorKey, bool obscured) =>
        _fullscreenObscured[monitorKey] = obscured;

    public void SetOnBattery(bool onBattery) => _onBattery = onBattery;

    public void SetSessionLocked(bool locked) => _sessionLocked = locked;

    public void SetSuspended(bool suspended) => _suspended = suspended;

    /// <summary>Reasons that pause every monitor regardless of what is on screen.</summary>
    public PauseReason GlobalReason
    {
        get
        {
            PauseReason reason = PauseReason.None;
            if (_suspended) reason |= PauseReason.Suspended;
            if (_sessionLocked) reason |= PauseReason.SessionLocked;
            if (_onBattery && PauseOnBattery) reason |= PauseReason.Battery;
            return reason;
        }
    }

    /// <summary>Full reason set for one monitor, combining global reasons with its fullscreen state.</summary>
    public PauseReason ReasonFor(string monitorKey)
    {
        PauseReason reason = GlobalReason;
        if (PauseOnFullscreen && _fullscreenObscured.GetValueOrDefault(monitorKey))
        {
            reason |= PauseReason.Fullscreen;
        }

        return reason;
    }

    public bool IsMonitorPaused(string monitorKey) => ReasonFor(monitorKey) != PauseReason.None;
}
