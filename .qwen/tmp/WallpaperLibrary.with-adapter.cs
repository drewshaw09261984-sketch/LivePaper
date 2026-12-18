namespace LivePaper.App;

/// <summary>
/// Minimal wallpaper library store for Phase 4: imported MP4s live under
/// <c>%APPDATA%\LivePaper\Wallpapers</c> (Task 4.2 will add the gallery UI and importer on top).
/// </summary>
/// <summary>
/// Adapts the window's active injection mode to the lifecycle supervisor. Top-level by necessity:
/// a nested class inside the WinRT-derived Window perturbed its generated marshalling and crashed
/// Microsoft.UI.Xaml.dll at activation (empirically bisected 2026-12-17).
/// </summary>
internal sealed class WindowPlayback : LivePaper.Core.Lifecycle.IWallpaperPlayback
{
    private readonly MainWindow _window;

    public WindowPlayback(MainWindow window) => _window = window;

    public IReadOnlyList<LivePaper.Core.Lifecycle.PlaybackSlot> GetSlots() => _window.GetSlotsCore();
}

internal static class WallpaperLibrary
{
    public static string LibraryDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LivePaper", "Wallpapers");

    public static IReadOnlyList<string> Scan()
    {
        Directory.CreateDirectory(LibraryDir);
        return Directory.EnumerateFiles(LibraryDir, "*.mp4", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
