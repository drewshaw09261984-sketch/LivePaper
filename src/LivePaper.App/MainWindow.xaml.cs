using LivePaper.Core.Video;
using LivePaper.Core.Win32;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace LivePaper.App;

public sealed partial class MainWindow : Window
{
    private readonly WorkerWInjector _injector = new();
    private WallpaperWindowHost? _host;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(900, 580));
        Closed += OnMainWindowClosed;
        RefreshDiagnostics("Ready. Click 'Inject Test Host' to spawn/locate WorkerW and attach the test window.");
    }

    private void OnInjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _host?.Dispose();
            _host = new WallpaperWindowHost(_injector);
            var verification = _host.Start(visualOptions: GetSelectedVisualOptions());

            InjectButton.IsEnabled = false;
            DetachButton.IsEnabled = true;
            SetVideoControlsEnabled(true);

            RefreshDiagnostics(
                $"Injected test host successfully.\n" +
                $"Verification Passed: {verification.Passed}\n" +
                $"  Host Handle:        0x{verification.HostHandle.ToInt64():X}\n" +
                $"  Expected Parent:    0x{verification.ExpectedParentHandle.ToInt64():X}\n" +
                $"  Actual Parent:      0x{verification.ActualParentHandle.ToInt64():X}\n" +
                $"  Behind Icons (Z):   {verification.IsBehindDesktopIcons}\n" +
                $"  Input-Transparent:  {verification.HasInputTransparentExStyles}\n" +
                $"  Window Rect:        {verification.WindowRect}\n" +
                $"  {verification.Notes}");
        }
        catch (Exception ex)
        {
            _host?.Dispose();
            _host = null;
            InjectButton.IsEnabled = true;
            DetachButton.IsEnabled = false;
            SetVideoControlsEnabled(false);
            RefreshDiagnostics($"Injection failed: {ex.Message}");
        }
    }

    private void OnDetachClick(object sender, RoutedEventArgs e)
    {
        _host?.Dispose();
        _host = null;
        InjectButton.IsEnabled = true;
        DetachButton.IsEnabled = false;
        SetVideoControlsEnabled(false);
        RefreshDiagnostics("Detached and destroyed test WallpaperWindowHost.");
    }

    private void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (_host is { IsRunning: true })
        {
            var verification = _host.Verify();
            RefreshDiagnostics(
                $"Live Verification Passed: {verification.Passed}\n" +
                $"  IsWindowValid:      {verification.IsWindowValid}\n" +
                $"  IsWindowVisible:    {verification.IsWindowVisible}\n" +
                $"  Parent Match:       {verification.ActualParentHandle == verification.ExpectedParentHandle} " +
                $"(0x{verification.ActualParentHandle.ToInt64():X})\n" +
                $"  WS_CHILD Set:       {verification.HasChildStyle}\n" +
                $"  WS_POPUP Cleared:   {verification.LacksPopupStyle}\n" +
                $"  Input-Transparent:  {verification.HasInputTransparentExStyles}\n" +
                $"  Behind Desktop Icons: {verification.IsBehindDesktopIcons}\n" +
                $"  Window Rect:        {verification.WindowRect}");
        }
        else
        {
            RefreshDiagnostics("No active WallpaperWindowHost. Inspecting shell topology only.");
        }
    }

    private void OnColorPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_host is { IsRunning: true })
        {
            _host.SetVisualOptions(GetSelectedVisualOptions());
        }
    }

    private void OnLoadVideoClick(object sender, RoutedEventArgs e)
    {
        if (_host is not { IsRunning: true })
        {
            RefreshDiagnostics("Inject the test host before loading a video.");
            return;
        }

        string path = VideoPathTextBox.Text.Trim().Trim('"');
        if (path.Length == 0)
        {
            RefreshDiagnostics("Enter the full path to an MP4 file first.");
            return;
        }

        try
        {
            // Subscribe before Open so the first MediaOpened/MediaFailed notification cannot be missed.
            IVideoPlayer player = _host.CreateVideoPlayer();
            player.FitMode = GetSelectedFitMode();
            player.MediaOpened += OnVideoOpened;
            player.MediaFailed += OnVideoFailed;

            player.Open(path);
            _host.SetVideoPlayer(player);
            player.Play();

            StopVideoButton.IsEnabled = true;
            RefreshDiagnostics($"Loading '{Path.GetFileName(path)}'…");
        }
        catch (Exception ex)
        {
            RefreshDiagnostics($"Video load failed: {ex.Message}");
        }
    }

    private void OnStopVideoClick(object sender, RoutedEventArgs e)
    {
        if (_host is null)
        {
            return;
        }

        // The host owns the attached player, so this also disposes it.
        _host.SetVideoPlayer(null);
        StopVideoButton.IsEnabled = false;
        RefreshDiagnostics("Video detached; static fill restored.");
    }

    private void OnFitModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_host?.VideoPlayer is { } player)
        {
            player.FitMode = GetSelectedFitMode();
            RefreshDiagnostics($"Fit mode set to {player.FitMode}.");
        }
    }

    private void OnVideoOpened(object? sender, EventArgs e) =>
        RunOnUiThread(() =>
        {
            StopVideoButton.IsEnabled = true;
            RefreshDiagnostics("Video decoded; rendering behind desktop icons.");
        });

    private void OnVideoFailed(object? sender, VideoPlaybackError error) =>
        RunOnUiThread(() => RefreshDiagnostics($"Video engine failure: {error.Message}"));

    /// <summary>Media Foundation raises its events on a worker thread; UI updates must be marshalled back.</summary>
    private void RunOnUiThread(Action action)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => action());
        }
    }

    private void SetVideoControlsEnabled(bool enabled)
    {
        VideoPathTextBox.IsEnabled = enabled;
        LoadVideoButton.IsEnabled = enabled;
        FitModeComboBox.IsEnabled = enabled;
        StopVideoButton.IsEnabled = false;
    }

    private HostVisualOptions GetSelectedVisualOptions()
    {
        if (ColorPresetComboBox?.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            string[] parts = tag.Split(',');
            if (parts.Length == 4 &&
                byte.TryParse(parts[0], out byte r) &&
                byte.TryParse(parts[1], out byte g) &&
                byte.TryParse(parts[2], out byte b) &&
                bool.TryParse(parts[3], out bool grid))
            {
                return new HostVisualOptions(r, g, b, grid, "LivePaper • WorkerW Host");
            }
        }
        return HostVisualOptions.Default;
    }

    private VideoFitMode GetSelectedFitMode() =>
        FitModeComboBox?.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<VideoFitMode>(tag, out var mode)
            ? mode
            : VideoFitMode.Fill;

    private void RefreshDiagnostics(string statusMessage)
    {
        var topology = _injector.InspectCurrentTopology();
        var monitors = DisplayMonitorHelper.GetMonitors();

        var monitorLines = string.Join("\n", monitors.Select((m, i) =>
            $"  Monitor[{i}] {m.DeviceName} {(m.IsPrimary ? "(Primary)" : "")}: Bounds={m.Bounds}, WorkArea={m.WorkingArea}"));

        DiagnosticsTextBlock.Text =
            $"{statusMessage}\n\n" +
            $"=== Desktop Shell Topology ===\n" +
            $"  {topology.FormatSummary()}\n\n" +
            $"=== Video Engine ===\n" +
            $"  {DescribeVideo()}\n\n" +
            $"=== Active Displays ===\n" +
            $"{monitorLines}";
    }

    private string DescribeVideo()
    {
        IVideoPlayer? player = _host?.VideoPlayer;
        if (player is null)
        {
            return $"No video attached (static fill). DXGI presenter: {_host?.UsesDxgiPresenter ?? false}, " +
                   $"device video support: {_host?.SupportsVideoPlayback ?? false}";
        }

        return $"{Path.GetFileName(player.SourcePath ?? "?")} | State={player.State} | " +
               $"{player.NativeWidth}x{player.NativeHeight} | Duration={player.Duration:hh\\:mm\\:ss} | " +
               $"Position={player.Position:hh\\:mm\\:ss} | Fit={player.FitMode} | Loop={player.Loop} | Muted={player.IsMuted}";
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _host?.Dispose();
        _host = null;
    }
}
