using LivePaper.Core.Video;
using LivePaper.Core.Win32;
using Xunit;

namespace LivePaper.Core.Tests;

public class VideoEngineIntegrationTests
{
    [Fact]
    public void WallpaperWindowHost_ExposesVideoCapableDeviceAndAttachablePlayer()
    {
        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        using var host = new WallpaperWindowHost();
        host.Start(visualOptions: new HostVisualOptions(10, 20, 30, false, "Video device probe"));

        Assert.True(host.UsesDxgiPresenter, "Expected the DXGI flip-model presenter path.");
        Assert.True(
            host.SupportsVideoPlayback,
            "D3D11 device was not created with D3D11_CREATE_DEVICE_VIDEO_SUPPORT, so Media Foundation hardware decode is unavailable.");

        using IVideoPlayer player = host.CreateVideoPlayer();
        Assert.Equal(VideoPlaybackState.Unloaded, player.State);
        Assert.Null(player.SourcePath);
        Assert.Equal(TimeSpan.Zero, player.Position);
        Assert.Equal(TimeSpan.Zero, player.Duration);
        Assert.Equal(0, player.NativeWidth);
        Assert.Equal(0, player.NativeHeight);
        Assert.True(player.Loop, "Wallpaper looping must default to on.");
        Assert.True(player.IsMuted, "Wallpaper audio must default to muted.");

        // The host takes ownership, so detaching disposes the player; the trailing `using` must stay safe.
        host.SetVideoPlayer(player);
        Assert.Same(player, host.VideoPlayer);

        host.SetVideoPlayer(null);
        Assert.Null(host.VideoPlayer);
    }

    [Fact]
    public void CreateVideoPlayer_ThrowsBeforeHostIsStarted()
    {
        using var host = new WallpaperWindowHost();
        Assert.Throws<InvalidOperationException>(() => host.CreateVideoPlayer());
    }

    /// <summary>
    /// Full decode-and-playback check. Gated on <c>LIVEPAPER_TEST_VIDEO</c> pointing at a real MP4 because the
    /// repository ships no sample media; without it the test returns without asserting anything.
    /// </summary>
    [Fact]
    public void MediaEngineVideoPlayer_DecodesAndAdvancesWhenSampleMediaIsProvided()
    {
        string? sample = Environment.GetEnvironmentVariable("LIVEPAPER_TEST_VIDEO");
        if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample))
        {
            return;
        }

        Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        using var host = new WallpaperWindowHost();
        host.Start();
        Assert.True(host.SupportsVideoPlayback);

        using IVideoPlayer player = host.CreateVideoPlayer();

        string? failure = null;
        using var opened = new ManualResetEventSlim(false);
        player.MediaOpened += (_, _) => opened.Set();
        player.MediaFailed += (_, error) => failure = error.Message;

        player.Open(sample);
        host.SetVideoPlayer(player);
        player.Play();

        Assert.True(opened.Wait(TimeSpan.FromSeconds(15)), $"Media never opened. Failure: {failure}");
        Assert.Null(failure);
        Assert.True(player.HasVideo, "Sample media reported no video stream.");
        Assert.True(player.NativeWidth > 0 && player.NativeHeight > 0, $"Invalid native size {player.NativeWidth}x{player.NativeHeight}.");

        // The engine runs in frame-server mode: the host's render timer drives the presentation clock via
        // OnVideoStreamTick inside RenderFrame. Position must advance while that timer runs, and stay close
        // to wall-clock (the engine paces frames by time, so it must not run away faster than real time).
        TimeSpan first = player.Position;
        Thread.Sleep(750);
        TimeSpan second = player.Position;

        Assert.Null(failure);
        Assert.True(second > first, $"Playback position did not advance: {first} -> {second}.");
        double advancedSeconds = (second - first).TotalSeconds;
        Assert.True(
            advancedSeconds < 3.0,
            $"Playback ran away faster than wall-clock: advanced {advancedSeconds:F2}s in ~0.75s (frame-server tick pacing broken).");
        Assert.Equal(VideoPlaybackState.Playing, player.State);
    }
}
