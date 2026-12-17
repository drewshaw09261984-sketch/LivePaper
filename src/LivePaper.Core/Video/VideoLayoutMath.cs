using LivePaper.Core.Win32;

namespace LivePaper.Core.Video;

/// <summary>
/// Pure destination-rectangle math for <see cref="VideoFitMode"/> scaling.
/// Kept free of any D3D or Win32 state so fit behaviour is unit-testable without a device.
/// </summary>
public static class VideoLayoutMath
{
    /// <summary>
    /// Computes the destination rectangle (in destination-local pixels) that a source frame of
    /// <paramref name="sourceWidth"/>x<paramref name="sourceHeight"/> should be drawn into to cover a
    /// <paramref name="targetWidth"/>x<paramref name="targetHeight"/> surface under <paramref name="fitMode"/>.
    /// </summary>
    /// <remarks>
    /// The rectangle is centred on the target and may extend past its edges for <see cref="VideoFitMode.Fill"/>,
    /// where the decoder clips the overflow. Degenerate inputs fall back to the full target rectangle.
    /// </remarks>
    public static Win32Native.RECT ComputeDestinationRect(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight,
        VideoFitMode fitMode)
    {
        if (targetWidth <= 0 || targetHeight <= 0)
        {
            return new Win32Native.RECT(0, 0, 0, 0);
        }

        if (sourceWidth <= 0 || sourceHeight <= 0 || fitMode == VideoFitMode.Stretch)
        {
            return new Win32Native.RECT(0, 0, targetWidth, targetHeight);
        }

        double scale = fitMode == VideoFitMode.Fill
            ? Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight)
            : Math.Min((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);

        int scaledWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int scaledHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));

        // Integer division keeps the residual pixel on the right/bottom edge for odd remainders.
        int left = (targetWidth - scaledWidth) / 2;
        int top = (targetHeight - scaledHeight) / 2;

        return new Win32Native.RECT(left, top, left + scaledWidth, top + scaledHeight);
    }
}
