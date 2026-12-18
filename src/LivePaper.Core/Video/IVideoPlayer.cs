using LivePaper.Core.Win32;

namespace LivePaper.Core.Video;

/// <summary>
/// Lifecycle state of a video player instance.
/// </summary>
public enum VideoPlaybackState
{
    /// <summary>No media loaded.</summary>
    Unloaded = 0,
    /// <summary>Media is being opened/decoded but cannot render yet.</summary>
    Loading = 1,
    /// <summary>Frames are advancing and can be transferred.</summary>
    Playing = 2,
    /// <summary>Playback is suspended; the last decoded frame is still transferable.</summary>
    Paused = 3,
    /// <summary>Playback reached the end and looping is disabled.</summary>
    Ended = 4,
    /// <summary>The decoder or engine reported a fatal error.</summary>
    Faulted = 5
}

/// <summary>
/// Aspect-ratio fitting strategy used when mapping a source video frame onto the destination surface.
/// Mirrors WPF/WinUI <c>Stretch</c> semantics: <see cref="Fit"/> = Uniform,
/// <see cref="Fill"/> = UniformToFill (crop).
/// </summary>
public enum VideoFitMode
{
    /// <summary>Uniform: the entire frame stays visible, letterboxed or pillarboxed.</summary>
    Fit = 0,
    /// <summary>UniformToFill: the frame covers the whole destination, cropping the overflow.</summary>
    Fill = 1,
    /// <summary>Non-uniform: the frame is stretched to exactly match the destination.</summary>
    Stretch = 2
}

/// <summary>
/// Failure details raised through <see cref="IVideoPlayer.MediaFailed"/>.
/// </summary>
/// <param name="Message">Human-readable description.</param>
/// <param name="ErrorCode">Engine error code (HRESULT for Media Foundation failures).</param>
public sealed record VideoPlaybackError(string Message, int ErrorCode);

/// <summary>
/// Backend-agnostic video playback contract for the wallpaper engine.
/// Implementations decode video and transfer frames into a caller-owned <c>ID3D11Texture2D</c>
/// (normally the wallpaper swapchain backbuffer), so the desktop host owns all presentation.
/// </summary>
public interface IVideoPlayer : IDisposable
{
    VideoPlaybackState State { get; }

    /// <summary>Absolute path of the currently loaded media file, or null when unloaded.</summary>
    string? SourcePath { get; }

    /// <summary>Total media duration, or <see cref="TimeSpan.Zero"/> while unknown.</summary>
    TimeSpan Duration { get; }

    /// <summary>Current playback position.</summary>
    TimeSpan Position { get; }

    bool HasVideo { get; }
    bool HasAudio { get; }

    /// <summary>Decoded frame dimensions in pixels; zero until metadata is available.</summary>
    int NativeWidth { get; }
    int NativeHeight { get; }

    /// <summary>Restarts from the beginning automatically on end-of-stream (gapless wallpaper looping).</summary>
    bool Loop { get; set; }

    bool IsMuted { get; set; }

    /// <summary>Linear volume in the range 0.0 to 1.0.</summary>
    double Volume { get; set; }

    /// <summary>Playback speed multiplier; 1.0 is normal speed.</summary>
    double PlaybackRate { get; set; }

    VideoFitMode FitMode { get; set; }

    /// <summary>Raised once metadata is available and the first frame can be rendered.</summary>
    event EventHandler? MediaOpened;

    /// <summary>Raised when playback reaches the end and looping is disabled.</summary>
    event EventHandler? MediaEnded;

    /// <summary>Raised on decode, source-resolution or device errors.</summary>
    event EventHandler<VideoPlaybackError>? MediaFailed;

    /// <summary>Resolves and loads <paramref name="filePath"/> without starting playback.</summary>
    void Open(string filePath);

    void Play();
    void Pause();
    void Seek(TimeSpan position);

    /// <summary>Stops playback and releases the media source, keeping the player reusable.</summary>
    void Stop();

    /// <summary>
    /// Advances the playback clock one frame-server tick and reports whether a newly decoded frame
    /// is ready for <see cref="RenderFrame"/>. Presenters call this on their render timer and repaint
    /// only when it returns true, so GPU work tracks the media frame rate instead of the display rate.
    /// Returns false while paused, unloaded, or when no new frame is due.
    /// </summary>
    bool AdvanceFrame();

    /// <summary>
    /// Transfers the most recently decoded frame into <paramref name="destinationTexture"/>
    /// (an <c>ID3D11Texture2D</c>) clipped to <paramref name="destinationRect"/>.
    /// Returns false when no frame is ready or the transfer failed.
    /// </summary>
    bool RenderFrame(IntPtr destinationTexture, Win32Native.RECT destinationRect);
}
