using LivePaper.Core.Lifecycle;
using LivePaper.Core.Video;
using LivePaper.Core.Win32;
using Xunit;

namespace LivePaper.Core.Tests;

public class LifecycleTests
{
    [Fact]
    public void PausePolicy_FullscreenPausesOnlyTheObscuredMonitor()
    {
        var policy = new PausePolicy();
        policy.SetFullscreenObscured("MON1", true);
        policy.SetFullscreenObscured("MON2", false);

        Assert.Equal(PauseReason.Fullscreen, policy.ReasonFor("MON1"));
        Assert.Equal(PauseReason.None, policy.ReasonFor("MON2"));
        Assert.True(policy.IsMonitorPaused("MON1"));
        Assert.False(policy.IsMonitorPaused("MON2"));
    }

    [Fact]
    public void PausePolicy_GlobalReasonsPauseEveryMonitor_AndTogglesDisableThem()
    {
        var policy = new PausePolicy();
        policy.SetOnBattery(true);
        policy.SetSessionLocked(true);
        policy.SetSuspended(true);

        Assert.Equal(
            PauseReason.Battery | PauseReason.SessionLocked | PauseReason.Suspended,
            policy.ReasonFor("ANY"));

        var permissive = new PausePolicy { PauseOnBattery = false };
        permissive.SetOnBattery(true);
        Assert.Equal(PauseReason.None, permissive.ReasonFor("ANY"));

        var noFullscreen = new PausePolicy { PauseOnFullscreen = false };
        noFullscreen.SetFullscreenObscured("MON1", true);
        Assert.Equal(PauseReason.None, noFullscreen.ReasonFor("MON1"));
    }

    [Fact]
    public void FullscreenDetector_Covers_MatchesOnlyFullSpan()
    {
        var monitor = new Win32Native.RECT(0, 0, 2560, 1440);

        // Exact cover and over-span both count...
        Assert.True(FullscreenDetector.Covers(new Win32Native.RECT(0, 0, 2560, 1440), monitor));
        Assert.True(FullscreenDetector.Covers(new Win32Native.RECT(-10, -10, 2600, 1500), monitor));

        // ...but a maximized window leaving the taskbar strip does not.
        Assert.False(FullscreenDetector.Covers(new Win32Native.RECT(0, 0, 2560, 1410), monitor));
        Assert.False(FullscreenDetector.Covers(new Win32Native.RECT(100, 100, 2000, 1200), monitor));
    }

    [Fact]
    public void FullscreenDetector_OnPlainDesktop_NoMonitorIsObscured()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        foreach (DisplayMonitorInfo monitor in DisplayMonitorHelper.GetMonitors())
        {
            Assert.False(
                FullscreenDetector.IsMonitorObscured(monitor.Bounds),
                $"{monitor.DeviceName} reported obscured while the plain desktop is in front.");
        }
    }

    [Fact]
    public void Supervisor_PausesOnlyPlayingPlayersAndResumesOnlyOnesItPaused()
    {
        var playing = new FakePlayer { State = VideoPlaybackState.Playing };
        var userPaused = new FakePlayer { State = VideoPlaybackState.Paused };
        var playback = new FakePlayback(
            new PlaybackSlot("MON1", new Win32Native.RECT(0, 0, 100, 100), playing),
            new PlaybackSlot("MON2", new Win32Native.RECT(100, 0, 200, 100), userPaused));

        // Observer passed in but never started: no OS threads, policy driven directly.
        using var observer = new PowerStateObserver();
        using var supervisor = new PlaybackSupervisor(playback, observer);

        supervisor.Policy.SetOnBattery(true);
        supervisor.RefreshNow();
        Assert.Equal(1, playing.PauseCalls);
        Assert.Equal(VideoPlaybackState.Paused, playing.State);
        Assert.Equal(0, userPaused.PauseCalls);
        Assert.True(supervisor.IsPausedBySupervisor("MON1"));

        supervisor.Policy.SetOnBattery(false);
        supervisor.RefreshNow();
        Assert.Equal(1, playing.PlayCalls);
        Assert.Equal(VideoPlaybackState.Playing, playing.State);
        Assert.False(supervisor.IsPausedBySupervisor("MON1"));

        // A player the user paused must not be auto-resumed.
        Assert.Equal(0, userPaused.PlayCalls);
    }

    private sealed class FakePlayback(params PlaybackSlot[] slots) : IWallpaperPlayback
    {
        public IReadOnlyList<PlaybackSlot> GetSlots() => slots;
    }

    private sealed class FakePlayer : IVideoPlayer
    {
        public int PauseCalls;
        public int PlayCalls;

        public VideoPlaybackState State { get; set; } = VideoPlaybackState.Unloaded;
        public string? SourcePath => null;
        public TimeSpan Duration => TimeSpan.Zero;
        public TimeSpan Position => TimeSpan.Zero;
        public bool HasVideo => true;
        public bool HasAudio => false;
        public int NativeWidth => 0;
        public int NativeHeight => 0;
        public bool Loop { get; set; }
        public bool IsMuted { get; set; }
        public double Volume { get; set; }
        public double PlaybackRate { get; set; } = 1.0;
        public VideoFitMode FitMode { get; set; }

        public event EventHandler? MediaOpened { add { } remove { } }
        public event EventHandler? MediaEnded { add { } remove { } }
        public event EventHandler<VideoPlaybackError>? MediaFailed { add { } remove { } }

        public void Open(string filePath) { }
        public void Play() { PlayCalls++; State = VideoPlaybackState.Playing; }
        public void Pause() { PauseCalls++; State = VideoPlaybackState.Paused; }
        public void Seek(TimeSpan position) { }
        public void Stop() => State = VideoPlaybackState.Unloaded;
        public bool AdvanceFrame() => false;
        public bool RenderFrame(IntPtr destinationTexture, Win32Native.RECT destinationRect) => false;
        public void Dispose() { }
    }
}
