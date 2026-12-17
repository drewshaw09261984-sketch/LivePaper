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
  - Pending: manual visual run — right-click context menu and drag-selection box not yet confirmed on a live desktop.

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
  - Gapless looping via `SetLoop`, muted by default, volume/rate/seek hooks exposed.
- [x] **Task 2.3:** Implement aspect ratio fitting modes:
  - Uniform / Fit (black bars), UniformToFill / Fill (crop to screen aspect ratio), Stretch.
  - Selectable at runtime from the harness UI; letterbox bars are filled with the host background color.
- [ ] **Task 2.4:** Multi-monitor rendering support:
  - Query active screens via Win32 (`DisplayMonitorHelper` already enumerates monitors).
  - Instantiate separate video playback windows per monitor.
- [ ] **Task 2.5:** Benchmark memory and GPU usage across 1080p and 4K MP4 test loops.

**Milestone 2:** MP4 video plays and loops smoothly behind desktop icons on single and multiple monitors with minimal system overhead. *(Single-monitor decode path verified by `VideoEngineIntegrationTests` against real media — engine opens, reports native size, and position advances; on-screen frame output still needs a manual visual check, and multi-monitor is not started.)*

---

## Phase 3: Background Lifecycle & Performance Optimization
**Goal:** Automate lifecycle, focus detection, and power management.

- [ ] **Task 3.1:** Implement Fullscreen App Detector:
  - Check active foreground window bounds via `GetForegroundWindow` + `GetWindowRect`.
  - Pause playback per-monitor when a fullscreen app or game covers that display.
- [ ] **Task 3.2:** Implement Power State Observer:
  - Listen for battery/AC transitions (`WM_POWERBROADCAST`, `PBT_APMPOWERSTATUSCHANGE`).
  - Automatically pause or reduce frame rate when on battery power.
- [ ] **Task 3.3:** Implement System Events Handling:
  - Lock/Unlock screen detection (`SessionSwitch` events) -> pause video when locked.
  - Sleep/Wake state handling (`PowerRegisterSuspendResumeNotification`) -> gracefully suspend and resume playback pipeline.
- [ ] **Task 3.4:** Implement Explorer.exe Crash Recovery:
  - Listen for `TaskbarCreated` Windows message.
  - Automatically re-inject into newly created `WorkerW` when Windows Explorer restarts.

**Milestone 3:** Wallpaper pauses autonomously when gaming, working full-screen, running on battery, or locked, utilizing `<1%` idle CPU.

---

## Phase 4: UI, Library Management & System Tray
**Goal:** User-friendly management application and system tray control.

- [ ] **Task 4.1:** Develop System Tray Utility (`LivePaper.App`):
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

- [ ] **Task 5.1:** Handle DPI Scaling & Monitor Geometry Changes:
  - Dynamically resize and reposition windows on `WM_DISPLAYCHANGE` and DPI scaling modifications.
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

- [ ] **Task 6.1:** Build Inno Setup or WiX installer script:
  - Non-admin user installation support.
  - Automatically registers startup shortcut.
  - Handles upgrade over running instance (terminates running process safely).
- [ ] **Task 6.2:** Code signing (Self-signed / Authenticode setup).
- [ ] **Task 6.3:** Automated GitHub Actions build pipeline to produce `.exe` and `.msi`/`.zip` release artifacts.
- [ ] **Task 6.4:** User documentation, README, and Troubleshooting Guide.

**Milestone 6:** Publicly deployable installer artifact ready for end-user distribution.
