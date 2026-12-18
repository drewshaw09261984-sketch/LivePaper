# PHASES.md

## Roadmap & Implementation Milestones: LivePaper

This roadmap breaks down the development of **LivePaper** into 6 execution phases, taking it from a raw Win32 proof-of-concept to a production-ready Windows application.

---

## Phase 1: Core Win32 Foundation & WorkerW Injection
**Goal:** Successfully spawn a window behind desktop icons and maintain parent-child attachment.

- [x] **Task 1.1:** Setup repository and project structure (.NET 8 solution: `LivePaper.Core`, `LivePaper.App`).
- [x] **Task 1.2:** Implement Win32 P/Invoke wrapper (`Win32Native.cs`) with `FindWindow`, `SendMessageTimeout`, `EnumWindows`, `SetParent`, `SetWindowPos`, `GetWindowLong`/`SetWindowLong`.
- [x] **Task 1.3:** Implement `WorkerW` finding logic:
  - Trigger `0x052C` message to `Progman`.
  - Traverse top-level windows to locate `WorkerW` adjacent to `SHELLDLL_DefView`.
  - Handles classic sibling `WorkerW` (Win10 / Win11 ≤23H2) and raised `Progman` child `WorkerW` (Win11 24H2+).
- [x] **Task 1.4:** Create `WallpaperWindowHost`: a borderless, input-transparent native window injected into the discovered `WorkerW`.
  - D3D11/DXGI flip-model presenter (`DxgiSurfacePresenter.cs`) for `WS_EX_NOREDIRECTIONBITMAP` Progman, with GDI fallback.
- [ ] **Task 1.5:** Test desktop icons, right-click context menu, and desktop selection box interactivity (verify they remain in front of the injected window).
  - Automated: `WorkerWIntegrationTests` asserts parenting, styles, Z-order, and `ChildWindowFromPointEx` hitting `SHELLDLL_DefView` (3/3 passing).
  - Manual visual run (2026-12-17): host + video confirmed compositing **behind** desktop icons on a live desktop (screenshot, `RaisedProgmanChildWorkerW`), desktop icons remain on top and usable. Still open: right-click context menu and drag-selection box spot-check over the wallpaper.

**Milestone 1:** A solid colored or static image window persistently rendering behind desktop icons without obscuring desktop functionality. *(Automated verification green; awaiting first manual visual confirmation.)*

---

## Phase 2: Video Playback Engine & HW Acceleration
**Goal:** Seamless, hardware-accelerated MP4 video rendering with gapless looping.

- [x] **Task 2.1:** Implement the video engine abstraction interface (`IVideoPlayer.cs`).
  - `Video/IVideoPlayer.cs` (state, metadata, loop/mute/volume/rate/fit, `MediaOpened`/`MediaEnded`/`MediaFailed`, `RenderFrame` into a caller-owned `ID3D11Texture2D`).
  - `Video/VideoLayoutMath.cs` — pure, unit-tested destination-rect math.
- [x] **Task 2.2:** Integrate Media Foundation player backend (LibVLCSharp rejected: keeps the footprint dependency-free).
  - `Video/MediaFoundationNative.cs` — hand-written IMFAttributes / IMFDXGIDeviceManager / IMFMediaEngineClassFactory / IMFMediaEngine bindings; vtable slots and GUIDs transcribed from the Windows SDK headers.
  - `Video/MediaEngineVideoPlayer.cs` — D3D11VA hardware decoding via `MF_MEDIA_ENGINE_DXGI_MANAGER`, `TransferVideoFrame` straight into the wallpaper swapchain backbuffer (no intermediate HWND).
  - Presenter now creates its D3D11 device with `D3D11_CREATE_DEVICE_VIDEO_SUPPORT | BGRA_SUPPORT` and enables `ID3D10Multithread` protection so MF decoder threads can share it.
  - **Frame-server clock drive (correctness fix):** because the engine renders headlessly into our DXGI surface with no output HWND, it runs in frame-server mode where the *app* owns the presentation clock. `RenderFrame` now calls `IMFMediaEngine::OnVideoStreamTick` (`MediaFoundationNative.EngineVideoStreamTick`, vtable slot 44) before each `TransferVideoFrame`. Without the tick the session opens and decodes but `GetCurrentTime` stays at 0 and only frame 0 is ever served — the wallpaper looks frozen/static. Verified against real MP4s (incl. 4K and video-only): position now advances at wall-clock rate.
  - Gapless looping via `SetLoop`, muted by default, volume/rate/seek hooks exposed.
- [x] **Task 2.3:** Implement aspect ratio fitting modes:
  - Uniform / Fit (black bars), UniformToFill / Fill (crop to screen aspect ratio), Stretch.
  - Selectable at runtime from the harness UI; letterbox bars are filled with the host background color.
- [x] **Task 2.4:** Multi-monitor rendering support:
  - `Win32/MultiMonitorWallpaperController.cs` injects one `WallpaperWindowHost` per active monitor (enumerated via `DisplayMonitorHelper`), all parented into the same virtual-screen-spanning WorkerW, each sized to its monitor's bounds with an independent D3D11 device + video player.
  - `PlayVideoEverywhere` opens the same file per monitor and reports per-slot success/failure; `FitMode` applies to all live players; `RefreshMonitors` rebuilds hosts only on display-set/bounds change (WM_DISPLAYCHANGE hook point) and resumes playback; `StopAll`/`Dispose` tear down in reverse.
  - Harness: "Inject All Monitors" button wires the controller alongside the single-host path (verify, color presets, load/stop, fit mode, diagnostics all monitor-aware).
  - Automated: `MultiMonitorIntegrationTests` asserts one verified host per monitor, matching bounds, a single shared WorkerW parent, no-op refresh when unchanged, and clean disposal (12/12 passing).
  - Pending: manual visual confirmation on a real multi-display setup (dev machine is single-monitor, so the >1 path is exercised by plumbing only).
- [x] **Task 2.5:** Benchmark memory and GPU usage across 1080p and 4K MP4 test loops.
  - `tools/LivePaper.Bench` (in solution): plays a video as the live wallpaper and samples process CPU (Task Manager semantics), per-process GPU via PDH `GPU Engine` counters summed across engines with a per-engine breakdown, and working-set/private memory; reports avg/peak against the DoD targets.
  - Optimization landed from benchmark findings: presentation is now frame-paced — the host repaints only when `IVideoPlayer.AdvanceFrame` (frame-server tick) reports a new decoded frame, and skips the fullscreen clear when the fit covers the buffer. Cut 1080p GPU from ~28% to ~16-18%.
  - Results on the dev machine (2560x1440 display, Fill fit, 10s sample after 3s warmup):
    - 1080p (Sakura Tree Girl, 1920x1080): CPU avg 0.06-0.36% PASS; GPU avg ~16-18% FAIL (3D ~10%, Video Codec ~8%); WS ~152-190MB.
    - 4K (Fantasy Girl Smoking, 3840x2160): CPU avg 0.36% PASS; GPU avg ~54% FAIL (Video Codec ~30%, 3D ~24%); WS ~304MB.
  - Conclusion: CPU/memory are well within DoD; GPU exceeds the <5% target on this machine, dominated by hardware decode plus MF's NV12→BGRA conversion/present on the 3D engine.
  - Follow-ups (not yet implemented): NV12 flip-model swapchain so DWM composites YUV directly (removes the 3D-engine conversion), native-size swapchain surface with DWM scaling, decode-resolution cap for 4K sources.

**Milestone 2:** MP4 video plays and loops smoothly behind desktop icons on single and multiple monitors with minimal system overhead. *(Decode + real-time clock advance now verified by `VideoEngineIntegrationTests` against real media after the frame-server `OnVideoStreamTick` fix — position advances at wall-clock rate; per-monitor host plumbing verified by `MultiMonitorIntegrationTests`. Remaining gap is purely a manual visual check that frames composite on-screen behind the icons, plus a real multi-display run. Task 2.5 benchmarks not started.)*

---

## Phase 3: Background Lifecycle & Performance Optimization
**Goal:** Automate lifecycle, focus detection, and power management.

- [x] **Task 3.1:** Implement Fullscreen App Detector:
  - `Lifecycle/FullscreenDetector.cs`: `GetForegroundWindow` + `GetWindowRect`, counts as fullscreen only when the visible non-shell foreground window's rect fully covers the monitor rect (maximized windows leaving the taskbar strip do not qualify); shell classes and our own host class prefix are excluded.
  - `PlaybackSupervisor` polls every monitor once per second and pauses only the obscured monitor's player.
- [x] **Task 3.2:** Implement Power State Observer:
  - `Lifecycle/PowerStateObserver.cs`: hidden message-only window on a dedicated thread; `WM_POWERBROADCAST/PBT_APMPOWERSTATUSCHANGE` + `GetSystemPowerStatus` drives `PausePolicy.PauseOnBattery` (default on), pausing all monitors on DC power.
- [x] **Task 3.3:** Implement System Events Handling:
  - Same observer: `WTSRegisterSessionNotification` + `WM_WTSSESSION_CHANGE` (lock/unlock) pauses everywhere while locked; `PowerRegisterSuspendResumeNotification` delivers `PBT_APMSUSPEND`/`PBT_APMRESUMEAUTOMATIC` to suspend on sleep and resume on wake.
  - `Lifecycle/PausePolicy.cs` is the pure, unit-tested decision core (global reasons pause all monitors; fullscreen pauses per monitor; toggles disable reasons); `Lifecycle/PlaybackSupervisor.cs` applies decisions and only resumes players it paused itself.
- [x] **Task 3.4:** Implement Explorer.exe Crash Recovery:
  - Observer matches `RegisterWindowMessage("TaskbarCreated")`; the app then calls `MultiMonitorWallpaperController.RestartWallpapers()` (re-injects all hosts into the fresh WorkerW and resumes the current video) or re-injects the single test host.
  - Harness shows a live "Lifecycle" diagnostics section (battery/lock/suspend + per-monitor pause reason).
  - Automated: `LifecycleTests` covers policy math, cover-rect math, plain-desktop not obscured, and supervisor pause/resume ownership (17/17 passing).

**Milestone 3:** Wallpaper pauses autonomously when gaming, working full-screen, running on battery, or locked, utilizing `<1%` idle CPU. *(All four signals implemented and wired through `PausePolicy`/`PlaybackSupervisor` with unit coverage; bench shows ~0.1-0.4% CPU while playing. Live triggering of battery/lock/suspend still needs a manual spot-check — the dev machine is a desktop without a battery, so the battery path is verified by policy tests only.)*

---

## Phase 4: UI, Library Management & System Tray
**Goal:** User-friendly management application and system tray control.

- [x] **Task 4.1:** Develop System Tray Utility (`LivePaper.App`):
  - Minimizes completely to tray, no taskbar footprint unless library is open.
  - Context menu: Play/Pause, Mute/Unmute, Next, Select Monitor, Settings, Exit.
- [ ] **Task 4.2:** Build Wallpaper Library Dashboard (WinUI 3 / WPF):
  - Gallery grid with imported MP4 videos.
  - Auto-generate video thumbnail previews (via FFmpeg/Shell extraction).
  - "Add Video" drag-and-drop importer (copies file to `%APPDATA%\LivePaper\Wallpapers`).
- [ ] **Task 4.3:** Multi-Monitor UI Settings:
  - Interactive screen map allowing users to assign specific MP4s to Screen 1, Screen 2, or Span.
- [ ] **Task 4.4:** Settings Panel:
  - "Launch on Windows Startup" (Registry `HKCU\..\Run`).
  - Performance toggles: Pause on Fullscreen, Pause on Battery, Pause on Remote Desktop.
  - Video fit options, volume presets, UI theme (Dark/Light).

**Milestone 4:** Full interactive user interface with system tray controls, MP4 library importer, multi-monitor configuration, and startup settings.

---

## Phase 5: Testing, Hardening & Edge Cases
**Goal:** Robustness testing across diverse configurations and stress conditions.

- [x] **Task 5.1:** Handle DPI Scaling & Monitor Geometry Changes:
  - Dynamically resize and reposition windows on `WM_DISPLAYCHANGE` and DPI scaling modifications.
  - The power/lifecycle observer now receives `WM_DISPLAYCHANGE` and `WM_DPICHANGED`.
  - The app reattaches the active wallpaper host to the selected monitor's refreshed bounds and revalidates the WorkerW attachment.
- [ ] **Task 5.2:** Stress & Endurance Testing:
  - 48-hour continuous loop endurance test (monitoring memory leaks, GDI handles, and video decoder stability).
- [ ] **Task 5.3:** Multi-GPU & Hybrid Graphics Testing:
  - Ensure correct hardware decoding on laptops with dual GPUs (Intel/AMD integrated + NVIDIA/AMD discrete).
- [ ] **Task 5.4:** Comprehensive logging & diagnostics:
  - Write detailed logs to `%APPDATA%\LivePaper\logs\livepaper.log`.
  - Built-in error boundary catchers and crash reporting.

**Milestone 5:** Production-hardened engine passing multi-monitor, high-DPI, sleep/wake, and dual-GPU stress testing.

---

## Phase 6: Deployment & Distribution
**Goal:** Smooth installation, auto-updating, and public release.

- [x] **Task 6.1:** Build Inno Setup or WiX installer script:
  - Non-admin user installation support.
  - Automatically registers startup shortcut.
  - Handles upgrade over running instance (terminates running process safely).
- [ ] **Task 6.2:** Code signing (Self-signed / Authenticode setup).
- [ ] **Task 6.3:** Automated GitHub Actions build pipeline to produce `.exe` and `.msi`/`.zip` release artifacts.
- [ ] **Task 6.4:** User documentation, README, and Troubleshooting Guide.

**Milestone 6:** Publicly deployable installer artifact ready for end-user distribution.
