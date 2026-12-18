using LivePaper.Core.Lifecycle;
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
    private MultiMonitorWallpaperController? _controller;
    private PlaybackSupervisor? _supervisor;
    private TrayIconController? _tray;
    private string? _trayError;
    private bool _allowClose;
    private bool _activatedOnce;
    private string _lastStatus = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(900, 580));
        Closed += OnMainWindowClosed;

        _supervisor = new PlaybackSupervisor(new WindowPlayback(this));
        _supervisor.Observer.ExplorerRestarted += OnExplorerRestarted;
        _supervisor.StateChanged += (_, _) => RunOnUiThread(() => RefreshDiagnostics(_lastStatus));

        // Hide to tray instead of exiting; minimize also collapses into the tray so the app keeps
        // no taskbar footprint while wallpapering (Phase 4, Task 4.1).
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.Changed += OnAppWindowChanged;
        Activated += (_, _) => _activatedOnce = true;

        _tray = new TrayIconController { StateProvider = BuildTrayState };
        _tray.CommandSelected += OnTrayCommand;
        try
        {
            _tray.Start();
        }
        catch (Exception ex)
        {
            _tray = null;
            _trayError = ex.Message;
        }

        RefreshDiagnostics("Ready. Click 'Inject Test Host' to spawn/locate WorkerW and attach the test window.");
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowClose)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        // Before the first activation the presenter can report Minimized; hiding at that point
        // tears down XAML mid-activation, so only collapse to tray once we have been on screen.
        if (_activatedOnce && sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            sender.Hide();
        }
    }

    /// <summary>
    /// Adapts the window's active injection mode to the lifecycle supervisor. Kept off the Window
    /// class itself: putting a managed interface on a WinRT-derived class perturbs its generated
    /// marshalling and crashed Microsoft.UI.Xaml.dll at activation.
    /// </summary>
    private sealed class WindowPlayback(MainWindow window) : IWallpaperPlayback
    {
        public IReadOnlyList<PlaybackSlot> GetSlots() => window.GetSlotsCore();
    }

    internal IReadOnlyList<PlaybackSlot> GetSlotsCore()
    {
        if (_controller is { IsRunning: true })
        {
            return _controller.GetSlots();
        }

        if (_host is { IsRunning: true } && DisplayMonitorHelper.GetPrimaryMonitor() is { } primary)
        {
            return new[] { new PlaybackSlot(primary.DeviceName, primary.Bounds, _host.VideoPlayer) };
        }

        return Array.Empty<PlaybackSlot>();
    }

    private void OnExplorerRestarted(object? sender, EventArgs e) => RunOnUiThread(() =>
    {
        if (_controller is { IsRunning: true })
        {
            bool restarted = _controller.RestartWallpapers();
            RefreshDiagnostics(restarted
                ? "Explorer restarted: per-monitor hosts re-injected and video resumed."
                : "Explorer restarted: re-injection failed.");
            return;
        }

        if (_host is not null)
        {
            InjectSingleHost();
        }
    });

    private TrayIconController.TrayMenuState BuildTrayState()
    {
        IReadOnlyList<PlaybackSlot> slots = GetSlotsCore();
        List<IVideoPlayer> players = slots.Select(s => s.Player).Where(p => p is not null).Select(p => p!).ToList();
        string? activeKey = _controller is { IsRunning: true } || slots.Count == 0 ? null : slots[0].MonitorKey;

        return new TrayIconController.TrayMenuState(
            players.Count > 0,
            players.Any(p => p.State == VideoPlaybackState.Playing),
            players.Count == 0 || players[0].IsMuted,
            WallpaperLibrary.Scan().Count > 0,
            DisplayMonitorHelper.GetMonitors().Select(m => (m.DeviceName, m.IsPrimary)).ToList(),
            activeKey);
    }

    private void OnTrayCommand(object? sender, int command) => RunOnUiThread(() =>
    {
        switch (command)
        {
            case TrayIconController.IdPlayPause:
                TogglePlayPause();
                break;
            case TrayIconController.IdMute:
                ToggleMute();
                break;
            case TrayIconController.IdNext:
                PlayNext();
                break;
            case TrayIconController.IdAllMonitors:
                SwitchToAllMonitors();
                break;
            case TrayIconController.IdSettings:
                ShowMainWindow();
                break;
            case TrayIconController.IdExit:
                ExitApp();
                break;
            default:
                if (command >= TrayIconController.IdMonitorBase && command < TrayIconController.IdAllMonitors)
                {
                    SwitchToMonitor(command - TrayIconController.IdMonitorBase);
                }
                break;
        }
    });

    private void TogglePlayPause()
    {
        List<IVideoPlayer> players = GetSlotsCore().Select(s => s.Player).Where(p => p is not null).Select(p => p!).ToList();
        if (players.Count == 0)
        {
            return;
        }

        bool anyPlaying = players.Any(p => p.State == VideoPlaybackState.Playing);
        foreach (IVideoPlayer player in players)
        {
            if (anyPlaying)
            {
                if (player.State == VideoPlaybackState.Playing) player.Pause();
            }
            else if (player.State == VideoPlaybackState.Paused)
            {
                player.Play();
            }
        }

        RefreshDiagnostics(anyPlaying ? "Paused from tray." : "Resumed from tray.");
    }

    private void ToggleMute()
    {
        List<IVideoPlayer> players = GetSlotsCore().Select(s => s.Player).Where(p => p is not null).Select(p => p!).ToList();
        if (players.Count == 0)
        {
            return;
        }

        bool nowMuted = !players[0].IsMuted;
        foreach (IVideoPlayer player in players)
        {
            player.IsMuted = nowMuted;
        }

        RefreshDiagnostics(nowMuted ? "Audio muted." : "Audio unmuted.");
    }

    private void PlayNext()
    {
        IReadOnlyList<string> library = WallpaperLibrary.Scan();
        if (library.Count == 0)
        {
            RefreshDiagnostics($"Library is empty — add MP4s to {WallpaperLibrary.LibraryDir} (Task 4.2 importer coming).");
            return;
        }

        string? current = _controller?.CurrentVideoPath ?? _host?.VideoPlayer?.SourcePath;
        int index = -1;
        if (current is not null)
        {
            for (int i = 0; i < library.Count; i++)
            {
                if (string.Equals(library[i], current, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        PlayPath(library[(index + 1) % library.Count]);
    }

    private void SwitchToAllMonitors()
    {
        if (_controller is { IsRunning: true })
        {
            return;
        }

        string? resume = _host?.VideoPlayer?.SourcePath;
        InjectAllMonitors();
        if (_controller is { IsRunning: true } && resume is not null && File.Exists(resume))
        {
            PlayPath(resume);
        }
    }

    private void SwitchToMonitor(int index)
    {
        IReadOnlyList<DisplayMonitorInfo> monitors = DisplayMonitorHelper.GetMonitors();
        if (index < 0 || index >= monitors.Count)
        {
            return;
        }

        string? resume = _controller?.CurrentVideoPath ?? _host?.VideoPlayer?.SourcePath;
        InjectSingleHost(monitors[index]);
        if (_host is { IsRunning: true } && resume is not null && File.Exists(resume))
        {
            PlayPath(resume);
        }
    }

    private void ShowMainWindow()
    {
        AppWindow.Show();
        Activate();
    }

    private void ExitApp()
    {
        _allowClose = true;
        _tray?.Dispose();
        _tray = null;
        Close();
    }

    private bool IsAnyHostRunning => _host is { IsRunning: true } || _controller is { IsRunning: true };

    private void OnInjectClick(object sender, RoutedEventArgs e) => InjectSingleHost();

    private void InjectSingleHost(DisplayMonitorInfo? monitor = null)
    {
        try
        {
            _controller?.Dispose();
            _controller = null;
            _host?.Dispose();
            _host = new WallpaperWindowHost(_injector);
            var verification = _host.Start(monitor?.Bounds, GetSelectedVisualOptions());

            InjectButton.IsEnabled = false;
            InjectAllMonitorsButton.IsEnabled = false;
            DetachButton.IsEnabled = true;
            SetVideoControlsEnabled(true);
            _supervisor?.RefreshNow();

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

    private void OnInjectAllMonitorsClick(object sender, RoutedEventArgs e) => InjectAllMonitors();

    private void InjectAllMonitors()
    {
        try
        {
            _host?.Dispose();
            _host = null;
            _controller?.Dispose();
            _controller = new MultiMonitorWallpaperController(_injector);

            IReadOnlyList<MonitorWallpaperSlot> slots = _controller.StartAll();

            InjectButton.IsEnabled = false;
            InjectAllMonitorsButton.IsEnabled = false;
            DetachButton.IsEnabled = true;
            SetVideoControlsEnabled(true);
            _supervisor?.RefreshNow();

            string slotLines = string.Join("\n", slots.Select(s =>
                $"  {s.Monitor.DeviceName}{(s.Monitor.IsPrimary ? " (Primary)" : "")}: Bounds={s.Monitor.Bounds}, " +
                $"Host=0x{s.Host.Handle.ToInt64():X}, Passed={s.Verification.Passed}, BehindIcons={s.Verification.IsBehindDesktopIcons}"));

            RefreshDiagnostics(
                $"Injected {slots.Count} per-monitor host(s) into the shared WorkerW.\n{slotLines}");
        }
        catch (Exception ex)
        {
            _controller?.Dispose();
            _controller = null;
            InjectButton.IsEnabled = true;
            InjectAllMonitorsButton.IsEnabled = true;
            DetachButton.IsEnabled = false;
            SetVideoControlsEnabled(false);
            RefreshDiagnostics($"Multi-monitor injection failed: {ex.Message}");
        }
    }

    private void OnDetachClick(object sender, RoutedEventArgs e)
    {
        _host?.Dispose();
        _host = null;
        _controller?.Dispose();
        _controller = null;
        InjectButton.IsEnabled = true;
        InjectAllMonitorsButton.IsEnabled = true;
        DetachButton.IsEnabled = false;
        SetVideoControlsEnabled(false);
        RefreshDiagnostics("Detached and destroyed all wallpaper hosts.");
    }

    private void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (_controller is { IsRunning: true })
        {
            string lines = string.Join("\n", _controller.Slots.Select(s =>
            {
                DesktopAttachmentVerification v = s.Host.Verify();
                return $"  {s.Monitor.DeviceName}: Passed={v.Passed}, Parent=0x{v.ActualParentHandle.ToInt64():X}, " +
                       $"BehindIcons={v.IsBehindDesktopIcons}, InputTransparent={v.HasInputTransparentExStyles}, Rect={v.WindowRect}";
            }));
            RefreshDiagnostics($"Live verification of {_controller.Slots.Count} per-monitor host(s):\n{lines}");
            return;
        }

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
        if (_controller is { IsRunning: true })
        {
            HostVisualOptions selected = GetSelectedVisualOptions();
            foreach (MonitorWallpaperSlot slot in _controller.Slots)
            {
                slot.Host.SetVisualOptions(selected with
                {
                    Label = $"{selected.Label} • {slot.Monitor.DeviceName}"
                });
            }
            return;
        }

        if (_host is { IsRunning: true })
        {
            _host.SetVisualOptions(GetSelectedVisualOptions());
        }
    }

    private void OnLoadVideoClick(object sender, RoutedEventArgs e)
    {
        if (!IsAnyHostRunning)
        {
            RefreshDiagnostics("Inject a host before loading a video.");
            return;
        }

        string path = VideoPathTextBox.Text.Trim().Trim('"');
        if (path.Length == 0)
        {
            RefreshDiagnostics("Enter the full path to an MP4 file first.");
            return;
        }

        PlayPath(path);
    }

    /// <summary>Plays <paramref name="path"/> on whichever injection mode is active (tray + harness share this).</summary>
    private void PlayPath(string path)
    {
        if (_controller is { IsRunning: true })
        {
            _controller.FitMode = GetSelectedFitMode();
            IReadOnlyList<MonitorPlaybackResult> results = _controller.PlayVideoEverywhere(path);
            int ok = results.Count(r => r.Succeeded);
            StopVideoButton.IsEnabled = ok > 0;
            RefreshDiagnostics(ok > 0
                ? $"{ok}/{results.Count} monitor(s) playing '{Path.GetFileName(path)}'."
                : $"Playback failed on all monitors for '{Path.GetFileName(path)}'.");
        }
        else if (_host is { IsRunning: true })
        {
            PlayIntoHost(path);
        }
    }

    private void PlayIntoHost(string path)
    {
        try
        {
            // Subscribe before Open so the first MediaOpened/MediaFailed notification cannot be missed.
            IVideoPlayer player = _host!.CreateVideoPlayer();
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
        if (_controller is { IsRunning: true })
        {
            _controller.StopVideoEverywhere();
            StopVideoButton.IsEnabled = false;
            RefreshDiagnostics("Video detached on all monitors; static fill restored.");
            return;
        }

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
        if (_controller is { IsRunning: true })
        {
            _controller.FitMode = GetSelectedFitMode();
            RefreshDiagnostics($"Fit mode set to {_controller.FitMode} on all monitors.");
            return;
        }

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
        _lastStatus = statusMessage;
        var topology = _injector.InspectCurrentTopology();
        var monitors = DisplayMonitorHelper.GetMonitors();

        var monitorLines = string.Join("\n", monitors.Select((m, i) =>
            $"  Monitor[{i}] {m.DeviceName} {(m.IsPrimary ? "(Primary)" : "")}: Bounds={m.Bounds}, WorkArea={m.WorkingArea}"));

        string lifecycleLines = (_supervisor is null
            ? "  (supervisor not started)"
            : $"  OnBattery={_supervisor.Observer.IsOnBattery} Locked={_supervisor.Policy.IsSessionLocked} Suspended={_supervisor.Policy.IsSuspended}\n" +
              string.Join("\n", GetSlotsCore().Select(s =>
                  $"  {s.MonitorKey}: pauseReason={_supervisor.ReasonFor(s.MonitorKey)} " +
                  $"pausedBySupervisor={_supervisor.IsPausedBySupervisor(s.MonitorKey)} " +
                  $"player={s.Player?.State.ToString() ?? "none"}"))) +
            $"\n  Tray: {(_tray is null ? $"unavailable ({_trayError ?? "unknown error"})" : "active (right-click icon; double-click opens this window)")}";

        DiagnosticsTextBlock.Text =
            $"{statusMessage}\n\n" +
            $"=== Desktop Shell Topology ===\n" +
            $"  {topology.FormatSummary()}\n\n" +
            $"=== Video Engine ===\n" +
            $"  {DescribeVideo()}\n\n" +
            $"=== Lifecycle ===\n" +
            $"{lifecycleLines}\n\n" +
            $"=== Active Displays ===\n" +
            $"{monitorLines}";
    }

    private string DescribeVideo()
    {
        if (_controller is { IsRunning: true })
        {
            if (_controller.CurrentVideoPath is not { } controllerPath)
            {
                return $"No video attached (static fill on {_controller.Slots.Count} monitor(s)).";
            }

            string perMonitor = string.Join("\n  ", _controller.Slots.Select(s =>
            {
                IVideoPlayer? p = s.Host.VideoPlayer;
                return p is null
                    ? $"{s.Monitor.DeviceName}: static fill"
                    : $"{s.Monitor.DeviceName}: State={p.State} | {p.NativeWidth}x{p.NativeHeight} | " +
                      $"Pos={p.Position:hh\\:mm\\:ss} | Fit={p.FitMode}";
            }));
            return $"{Path.GetFileName(controllerPath)} | Loop | Muted\n  {perMonitor}";
        }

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
        _controller?.Dispose();
        _controller = null;
        _supervisor?.Dispose();
        _supervisor = null;
        _tray?.Dispose();
        _tray = null;
    }
}
