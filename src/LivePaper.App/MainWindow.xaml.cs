using System.Runtime.InteropServices;
using System.Text;
using LivePaper.Core.Lifecycle;
using LivePaper.Core.Video;
using LivePaper.Core.Win32;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Windows.Graphics;

namespace LivePaper.App;

public sealed partial class MainWindow : Window
{
    private readonly WorkerWInjector _injector = new();
    private WallpaperWindowHost? _host;
    private PlaybackSupervisor? _supervisor;
    private TrayIconController? _tray;
    private string? _trayError;
    private bool _allowClose;
    private bool _activatedOnce;
    private string? _selectedMonitorKey;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "livepaper.ico"));
        AppWindow.Resize(new SizeInt32(1220, 800));
        Closed += OnMainWindowClosed;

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

        RefreshDiagnostics("Ready. Click 'Test Desktop Layer' to spawn/locate WorkerW and attach the test window.");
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
        if (_activatedOnce &&
            sender.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            sender.Hide();
        }
    }

    private void OnDisplayGeometryChanged(object? sender, EventArgs e) =>
        RunOnUiThread(() =>
        {
            if (_host is not { IsRunning: true })
            {
                return;
            }

            DisplayMonitorInfo? monitor = _selectedMonitorKey is not null
                ? DisplayMonitorHelper.GetMonitors()
                    .FirstOrDefault(m => m.DeviceName == _selectedMonitorKey)
                : DisplayMonitorHelper.GetPrimaryMonitor();

            if (monitor is null)
            {
                monitor = DisplayMonitorHelper.GetPrimaryMonitor();
            }

            if (monitor is null)
            {
                return;
            }

            DesktopAttachmentVerification verification = _host.Reattach(monitor.Bounds);
            RefreshDiagnostics(
                verification.Passed
                    ? $"Display geometry changed; host resized and reattached to {monitor.DeviceName}. "
                    : $"Display geometry changed; host reattachment verification failed: {verification.Notes}");
        });

    private void OnExplorerRestarted(object? sender, EventArgs e) =>
        RunOnUiThread(() =>
        {
            if (_host is not { IsRunning: true })
            {
                return;
            }

            DisplayMonitorInfo? monitor = _selectedMonitorKey is not null
                ? DisplayMonitorHelper.GetMonitors()
                    .FirstOrDefault(m => m.DeviceName == _selectedMonitorKey)
                : DisplayMonitorHelper.GetPrimaryMonitor();

            monitor ??= DisplayMonitorHelper.GetPrimaryMonitor();
            if (monitor is null)
            {
                return;
            }

            DesktopAttachmentVerification verification = _host.Reattach(monitor.Bounds);
            RefreshDiagnostics(
                verification.Passed
                    ? $"Explorer restarted; wallpaper host reattached to {monitor.DeviceName}."
                    : $"Explorer restarted; wallpaper reattachment failed: {verification.Notes}");
        });

    private void EnsurePlaybackSupervisor()
    {
        if (_supervisor is not null)
        {
            return;
        }

        _supervisor = new PlaybackSupervisor(new WindowPlayback(this));
        _supervisor.Observer.DisplayGeometryChanged += OnDisplayGeometryChanged;
        _supervisor.Observer.ExplorerRestarted += OnExplorerRestarted;
    }

    internal IReadOnlyList<LivePaper.Core.Lifecycle.PlaybackSlot> GetSlotsCore()
    {
        if (_host is { IsRunning: true } && DisplayMonitorHelper.GetPrimaryMonitor() is { } primary)
        {
            return new[] { new LivePaper.Core.Lifecycle.PlaybackSlot(primary.DeviceName, primary.Bounds, _host.VideoPlayer) };
        }

        return Array.Empty<LivePaper.Core.Lifecycle.PlaybackSlot>();
    }

    private TrayIconController.TrayMenuState BuildTrayState()
    {
        IReadOnlyList<PlaybackSlot> slots = GetSlotsCore();
        IVideoPlayer? player = slots.Select(slot => slot.Player).FirstOrDefault(p => p is not null);

        return new TrayIconController.TrayMenuState(
            player is not null,
            player?.State == VideoPlaybackState.Playing,
            player?.IsMuted ?? true,
            WallpaperLibrary.Scan().Count > 1,
            DisplayMonitorHelper.GetMonitors()
                .Select(monitor => (monitor.DeviceName, monitor.IsPrimary))
                .ToList(),
            _selectedMonitorKey);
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
                _selectedMonitorKey = null;
                RefreshDiagnostics("Wallpaper target set to all monitors.");
                break;
            case TrayIconController.IdSettings:
                AppWindow.Show();
                Activate();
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
        IVideoPlayer? player = GetSlotsCore().Select(slot => slot.Player).FirstOrDefault(p => p is not null);
        if (player is null)
        {
            RefreshDiagnostics("No video is attached.");
            return;
        }

        if (player.State == VideoPlaybackState.Playing)
        {
            player.Pause();
            RefreshDiagnostics("Playback paused from tray.");
        }
        else
        {
            player.Play();
            RefreshDiagnostics("Playback resumed from tray.");
        }
    }

    private void ToggleMute()
    {
        IVideoPlayer? player = GetSlotsCore().Select(slot => slot.Player).FirstOrDefault(p => p is not null);
        if (player is null)
        {
            RefreshDiagnostics("No video is attached.");
            return;
        }

        player.IsMuted = !player.IsMuted;
        RefreshDiagnostics(player.IsMuted ? "Audio muted." : "Audio unmuted.");
    }

    private void PlayNext()
    {
        IReadOnlyList<string> library = WallpaperLibrary.Scan();
        if (library.Count == 0)
        {
            RefreshDiagnostics($"The wallpaper library is empty. Add MP4 files to {WallpaperLibrary.LibraryDir}.");
            return;
        }

        string? current = _host?.VideoPlayer?.SourcePath;
        int currentIndex = current is null
            ? -1
            : library.ToList().FindIndex(path => string.Equals(path, current, StringComparison.OrdinalIgnoreCase));
        string next = library[(currentIndex + 1) % library.Count];

        if (_host is { IsRunning: true })
        {
            PlayIntoHost(next);
        }
        else
        {
            RefreshDiagnostics("Test the desktop layer before selecting Next.");
        }
    }

    private void SwitchToMonitor(int index)
    {
        IReadOnlyList<DisplayMonitorInfo> monitors = DisplayMonitorHelper.GetMonitors();
        if (index < 0 || index >= monitors.Count)
        {
            return;
        }

        DisplayMonitorInfo monitor = monitors[index];
        string? resumePath = _host?.VideoPlayer?.SourcePath;
        _host?.Dispose();
        _host = new WallpaperWindowHost(_injector);

        try
        {
            _host.Start(monitor.Bounds, GetSelectedVisualOptions());
            EnsurePlaybackSupervisor();
            _selectedMonitorKey = monitor.DeviceName;
            InjectButton.IsEnabled = false;
            DetachButton.IsEnabled = true;
            SetVideoControlsEnabled(true);

            if (resumePath is not null)
            {
                PlayIntoHost(resumePath);
            }
            else
            {
                RefreshDiagnostics($"Wallpaper target set to {monitor.DeviceName}{(monitor.IsPrimary ? " (Primary)" : "")}.");
            }
        }
        catch (Exception ex)
        {
            _host.Dispose();
            _host = null;
            RefreshDiagnostics($"Could not target {monitor.DeviceName}: {ex.Message}");
        }
    }

    private void ExitApp()
    {
        _allowClose = true;
        _tray?.Dispose();
        _tray = null;
        Close();
    }

    private void OnInjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _host?.Dispose();
            _host = new WallpaperWindowHost(_injector);
            var verification = _host.Start(visualOptions: GetSelectedVisualOptions());
            EnsurePlaybackSupervisor();
            _selectedMonitorKey = DisplayMonitorHelper.GetPrimaryMonitor()?.DeviceName;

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
        _selectedMonitorKey = null;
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
            RefreshDiagnostics("Test the desktop layer before loading a video.");
            return;
        }

        string path = VideoPathTextBox.Text.Trim().Trim('"');
        if (path.Length == 0)
        {
            RefreshDiagnostics("Enter the full path to an MP4 file first.");
            return;
        }

        PlayIntoHost(path);
    }

    private void OnPreviewToggleClick(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var fileBuffer = new StringBuilder(32768);
        var dialog = new OpenFileName
        {
            StructSize = (uint)Marshal.SizeOf<OpenFileName>(),
            Owner = WinRT.Interop.WindowNative.GetWindowHandle(this),
            Filter = "Video files (*.mp4;*.mkv;*.webm;*.mov;*.avi)\0*.mp4;*.mkv;*.webm;*.mov;*.avi\0All Files (*.*)\0*.*\0\0",
            FilterIndex = 1,
            File = fileBuffer,
            MaxFile = (uint)fileBuffer.Capacity,
            InitialDirectory = GetVideoPickerInitialDirectory(VideoPathTextBox.Text),
            Title = "Select a video wallpaper",
            Flags = FileMustExist | PathMustExist | ExplorerDialog | NoChangeDirectory,
            DefaultExtension = "mp4"
        };

        if (GetOpenFileName(ref dialog))
        {
            VideoPathTextBox.Text = fileBuffer.ToString();
            return;
        }

        uint error = CommDlgExtendedError();
        if (error != 0)
        {
            RefreshDiagnostics($"Could not open video file dialog (0x{error:X8}).");
        }
    }

    private static string GetVideoPickerInitialDirectory(string path)
    {
        string videosDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string enteredPath = path.Trim().Trim('"');
        if (enteredPath.Length == 0)
        {
            return videosDirectory;
        }

        try
        {
            if (Directory.Exists(enteredPath))
            {
                return Path.GetFullPath(enteredPath);
            }

            string? containingDirectory = Path.GetDirectoryName(Path.GetFullPath(enteredPath));
            if (containingDirectory is not null && Directory.Exists(containingDirectory))
            {
                return containingDirectory;
            }
        }
        catch (ArgumentException)
        {
        }
        catch (NotSupportedException)
        {
        }
        catch (PathTooLongException)
        {
        }

        return videosDirectory;
    }

    private void PlayIntoHost(string path)
    {
        if (_host is not { IsRunning: true })
        {
            return;
        }

        try
        {
            IVideoPlayer player = _host.CreateVideoPlayer();
            player.FitMode = GetSelectedFitMode();
            player.MediaOpened += OnVideoOpened;
            player.MediaFailed += OnVideoFailed;

            player.Open(path);
            _host.SetVideoPlayer(player);
            player.Play();

            StopVideoButton.IsEnabled = true;
            RefreshDiagnostics($"Loading '{Path.GetFileName(path)}'...");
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
        DisplayMonitorInfo? monitor = monitors.FirstOrDefault(m => m.DeviceName == _selectedMonitorKey)
            ?? monitors.FirstOrDefault(m => m.IsPrimary)
            ?? monitors.FirstOrDefault();
        IVideoPlayer? player = _host?.VideoPlayer;
        DesktopAttachmentVerification? attachment = _host is { IsRunning: true }
            ? _host.Verify()
            : null;

        var monitorLines = string.Join("\n", monitors.Select((m, i) =>
            $"  Monitor[{i}] {m.DeviceName} {(m.IsPrimary ? "(Primary)" : "")}: Bounds={m.Bounds}, WorkArea={m.WorkingArea}"));

        TrayStatusTextBlock.Text = _tray is null ? "Unavailable" : "Active";
        SetStatusIndicator(TrayStatusDot, _tray is null ? "StatusRedBrush" : "StatusGreenBrush");

        string monitorSize = monitor is null
            ? "Unavailable"
            : $"{monitor.Bounds.Right - monitor.Bounds.Left} × {monitor.Bounds.Bottom - monitor.Bounds.Top} • " +
              $"{(monitor.IsPrimary ? "Primary" : "Secondary")}";
        DisplayStatusTextBlock.Text = monitorSize;
        SetStatusIndicator(DisplayStatusDot, monitor is null ? "StatusRedBrush" : "StatusNeutralBrush");

        string videoStatus;
        string videoStatusBrush;
        if (_host is not { IsRunning: true } host)
        {
            videoStatus = "No host";
            videoStatusBrush = "StatusNeutralBrush";
        }
        else if (!host.UsesDxgiPresenter)
        {
            videoStatus = "DXGI unavailable";
            videoStatusBrush = "StatusRedBrush";
        }
        else if (player is null)
        {
            videoStatus = "DXGI • Idle";
            videoStatusBrush = "StatusNeutralBrush";
        }
        else
        {
            videoStatus = $"DXGI • {player.State}";
            videoStatusBrush = player.State switch
            {
                VideoPlaybackState.Playing => "StatusGreenBrush",
                VideoPlaybackState.Faulted => "StatusRedBrush",
                _ => "StatusAmberBrush"
            };
        }

        VideoStatusTextBlock.Text = videoStatus;
        SetStatusIndicator(VideoStatusDot, videoStatusBrush);

        if (attachment is not null)
        {
            ShellStatusTextBlock.Text = attachment.Passed
                ? "Attached • Behind icons"
                : attachment.IsBehindDesktopIcons
                    ? "Attached • Check styles"
                    : "Attached • Z-order failed";
            SetStatusIndicator(
                ShellStatusDot,
                attachment.Passed
                    ? "StatusGreenBrush"
                    : attachment.IsBehindDesktopIcons
                        ? "StatusAmberBrush"
                        : "StatusRedBrush");
        }
        else if (topology.IsValid)
        {
            ShellStatusTextBlock.Text = "WorkerW ready • Detached";
            SetStatusIndicator(ShellStatusDot, "StatusNeutralBrush");
        }
        else
        {
            ShellStatusTextBlock.Text = "WorkerW unavailable";
            SetStatusIndicator(ShellStatusDot, "StatusRedBrush");
        }

        string previewState = player?.State.ToString().ToUpperInvariant()
            ?? (_host is { IsRunning: true } ? "READY" : "IDLE");
        string previewResolution = monitor is null
            ? "Display unavailable"
            : $"{monitor.Bounds.Right - monitor.Bounds.Left} × {monitor.Bounds.Bottom - monitor.Bounds.Top}";
        PreviewBadgeTextBlock.Text = $"{previewState} • {previewResolution}";
        PreviewMessageTextBlock.Text = player is not null
            ? $"{Path.GetFileName(player.SourcePath ?? "Wallpaper")} • {player.State}"
            : _host is { IsRunning: true }
                ? "Select a video to start playback"
                : "Test the desktop layer to begin";
        PreviewToggleIcon.Symbol = player?.State == VideoPlaybackState.Playing ? Symbol.Pause : Symbol.Play;
        PreviewToggleButton.IsEnabled = player is not null;

        string diagnostics =
            $"{statusMessage}\n\n" +
            $"=== System Tray ===\n" +
            $"  {(_tray is null ? $"Unavailable ({_trayError ?? "unknown error"})" : "Active - right-click for controls; double-click opens this window")}\n\n" +
            $"=== Desktop Shell Topology ===\n" +
            $"  {topology.FormatSummary()}\n\n" +
            $"=== Video Engine ===\n" +
            $"  {DescribeVideo()}\n\n" +
            $"=== Active Displays ===\n" +
            $"{monitorLines}";

        LatestStatusTextBlock.Text = statusMessage.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)[0];
        ToolTipService.SetToolTip(LatestStatusTextBlock, diagnostics);
    }

    private void SetStatusIndicator(Ellipse indicator, string brushResource) =>
        indicator.Fill = (Brush)MainRootGrid.Resources[brushResource];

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
        _supervisor?.Dispose();
        _supervisor = null;
        _tray?.Dispose();
        _tray = null;
        _host?.Dispose();
        _host = null;
    }

    private const uint FileMustExist = 0x00001000;
    private const uint PathMustExist = 0x00000800;
    private const uint ExplorerDialog = 0x00080000;
    private const uint NoChangeDirectory = 0x00000008;

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileName(ref OpenFileName fileName);

    [DllImport("comdlg32.dll", EntryPoint = "CommDlgExtendedError")]
    private static extern uint CommDlgExtendedError();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public uint StructSize;
        public IntPtr Owner;
        public IntPtr Instance;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Filter;
        public IntPtr CustomFilter;
        public uint MaxCustFilter;
        public uint FilterIndex;
        public StringBuilder? File;
        public uint MaxFile;
        public IntPtr FileTitle;
        public uint MaxFileTitle;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? InitialDirectory;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? DefaultExtension;
        public IntPtr CustomData;
        public IntPtr Hook;
        public IntPtr TemplateName;
        public IntPtr Reserved;
        public uint ReservedValue;
        public uint FlagsEx;
    }
}
