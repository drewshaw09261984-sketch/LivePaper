using LivePaper.Core.Video;
using LivePaper.Core.Win32;
using Xunit;

namespace LivePaper.Core.Tests;

public class VideoLayoutMathTests
{
    [Fact]
    public void ComputeDestinationRect_MatchingAspectRatio_FillsTargetForEveryMode()
    {
        foreach (VideoFitMode mode in Enum.GetValues<VideoFitMode>())
        {
            Win32Native.RECT rect = VideoLayoutMath.ComputeDestinationRect(1920, 1080, 1280, 720, mode);
            Assert.Equal(new Win32Native.RECT(0, 0, 1280, 720), rect);
        }
    }

    [Fact]
    public void ComputeDestinationRect_WiderSource_FitPillarboxesAndFillCrops()
    {
        // 4:3 frame into a 16:9 surface.
        Win32Native.RECT fit = VideoLayoutMath.ComputeDestinationRect(800, 600, 1600, 900, VideoFitMode.Fit);
        Assert.Equal(new Win32Native.RECT(200, 0, 1400, 900), fit);

        Win32Native.RECT fill = VideoLayoutMath.ComputeDestinationRect(800, 600, 1600, 900, VideoFitMode.Fill);
        Assert.Equal(new Win32Native.RECT(0, -150, 1600, 1050), fill);

        Win32Native.RECT stretch = VideoLayoutMath.ComputeDestinationRect(800, 600, 1600, 900, VideoFitMode.Stretch);
        Assert.Equal(new Win32Native.RECT(0, 0, 1600, 900), stretch);
    }

    [Fact]
    public void ComputeDestinationRect_NarrowerSource_FitLetterboxesAndFillCrops()
    {
        // 16:9 frame into a 4:3 surface.
        Win32Native.RECT fit = VideoLayoutMath.ComputeDestinationRect(1600, 900, 800, 600, VideoFitMode.Fit);
        Assert.Equal(new Win32Native.RECT(0, 75, 800, 525), fit);

        Win32Native.RECT fill = VideoLayoutMath.ComputeDestinationRect(1600, 900, 800, 600, VideoFitMode.Fill);
        Assert.Equal(new Win32Native.RECT(-133, 0, 934, 600), fill);
    }

    [Fact]
    public void ComputeDestinationRect_FitNeverExceedsTargetAndFillAlwaysCoversIt()
    {
        int[] sizes = { 1, 7, 480, 720, 1080, 1920, 3840 };

        foreach (int sourceWidth in sizes)
        foreach (int sourceHeight in sizes)
        foreach (int targetWidth in sizes)
        foreach (int targetHeight in sizes)
        {
            Win32Native.RECT fit = VideoLayoutMath.ComputeDestinationRect(
                sourceWidth, sourceHeight, targetWidth, targetHeight, VideoFitMode.Fit);

            Assert.True(fit.Left >= 0, $"Fit left {fit.Left} outside target for {sourceWidth}x{sourceHeight} -> {targetWidth}x{targetHeight}");
            Assert.True(fit.Top >= 0, $"Fit top {fit.Top} outside target");
            Assert.True(fit.Right <= targetWidth, $"Fit right {fit.Right} exceeds target width {targetWidth}");
            Assert.True(fit.Bottom <= targetHeight, $"Fit bottom {fit.Bottom} exceeds target height {targetHeight}");

            Win32Native.RECT fill = VideoLayoutMath.ComputeDestinationRect(
                sourceWidth, sourceHeight, targetWidth, targetHeight, VideoFitMode.Fill);

            Assert.True(fill.Left <= 0, $"Fill left {fill.Left} leaves a gap");
            Assert.True(fill.Top <= 0, $"Fill top {fill.Top} leaves a gap");
            Assert.True(fill.Right >= targetWidth, $"Fill right {fill.Right} does not cover {targetWidth}");
            Assert.True(fill.Bottom >= targetHeight, $"Fill bottom {fill.Bottom} does not cover {targetHeight}");
        }
    }

    [Fact]
    public void ComputeDestinationRect_DegenerateInputs_FallBackSafely()
    {
        Assert.Equal(new Win32Native.RECT(0, 0, 0, 0), VideoLayoutMath.ComputeDestinationRect(1920, 1080, 0, 1080, VideoFitMode.Fill));
        Assert.Equal(new Win32Native.RECT(0, 0, 0, 0), VideoLayoutMath.ComputeDestinationRect(1920, 1080, 1920, -1, VideoFitMode.Fit));

        // Unknown frame size (metadata not loaded yet) must still produce a usable full-target rect.
        Assert.Equal(new Win32Native.RECT(0, 0, 1920, 1080), VideoLayoutMath.ComputeDestinationRect(0, 0, 1920, 1080, VideoFitMode.Fill));
    }
}
