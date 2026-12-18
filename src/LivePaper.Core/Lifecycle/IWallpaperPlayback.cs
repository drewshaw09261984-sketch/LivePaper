using LivePaper.Core.Video;
using LivePaper.Core.Win32;

namespace LivePaper.Core.Lifecycle;

/// <summary>One monitor's wallpaper playback as seen by the lifecycle supervisor.</summary>
public sealed record PlaybackSlot(string MonitorKey, Win32Native.RECT Bounds, IVideoPlayer? Player);

/// <summary>
/// Anything the lifecycle supervisor can pause/resume per monitor: the multi-monitor controller
/// or a single injected host wrapped by the app.
/// </summary>
public interface IWallpaperPlayback
{
    IReadOnlyList<PlaybackSlot> GetSlots();
}
