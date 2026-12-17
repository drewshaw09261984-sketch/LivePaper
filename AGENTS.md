# AGENTS.md

This document defines the specialized AI Agent roles, responsibilities, skills, and communication protocols for developing **LivePaper** — a lightweight, high-performance Windows application that enables playing MP4 videos as live interactive desktop wallpapers.

---

## Agent Registry & Matrix

| Agent Name | Primary Role | Core Ownership | Key Tooling / Tech Stack |
| :--- | :--- | :--- | :--- |
| **Lead Architect Agent** | System architecture, APIs, data flow, lifecycle | Overall architecture, design patterns, cross-agent coordination | Win32 Architecture, UML, C#/.NET 8, P/Invoke |
| **Win32 & OS Hooking Agent** | Desktop window manipulation, WorkerW injection | `WorkerW` traversal, message `0x052C`, Z-order, mouse pass-through | Win32 API, `user32.dll`, `dwmapi.dll`, P/Invoke |
| **Video Engine Agent** | Video decoding, HW acceleration, rendering | Media Foundation / LibVLCSharp, Direct3D, aspect ratio fitting | Media Foundation, LibVLC, DXVA2, D3D11, FFmpeg |
| **UI/UX & Frontend Agent** | Settings, tray, library, gallery manager | WinUI 3 / WPF (ModernWpf), XAML, Acrylic/Mica, TrayNotify | WinUI 3 / WPF, CommunityToolkit, Windows App SDK |
| **Resource & Power Watcher Agent** | Performance optimization, focus & power monitoring | Fullscreen detection, battery state, CPU/GPU throttling | `GetForegroundWindow`, `PowerRegisterSuspendResumeNotification` |
| **QA, Compatibility & Diagnostics Agent** | Multi-monitor, edge cases, error logging | Multi-display geometry, DPI scaling, Sleep/Wake recovery | NUnit/xUnit, EventViewer, Windows Performance Toolkit |
| **DevOps & Release Agent** | Packaging, auto-start, installation, updater | MSIX / Inno Setup, CI/CD, auto-launch registry, signing | Inno Setup, WiX Toolset, GitHub Actions, MSIX packaging |

---

## Detailed Agent Profiles

### 1. Lead Architect Agent (`agent-architect`)
* **Objective:** Design the single-process system topology, define component boundaries, data models, and in-memory event channels.
* **Key Responsibilities:**
  - Define the unified single-process architecture (`LivePaper.exe`) where UI and playback share memory safely.
  - Specify configuration schemas (`config.json`, playlist formats, multi-monitor metadata).
  - Design the lifecycle states: `Stopped`, `Loading`, `Playing`, `Paused (Focused App)`, `Paused (Battery)`, `Suspended (Sleep)`.
* **Deliverables:** Architecture diagrams, data models, internal interfaces, file structures.

### 2. Win32 & OS Hooking Agent (`agent-win32-core`)
* **Objective:** Inject and maintain the video playback window directly behind desktop icons using the Windows `WorkerW` technique.
* **Key Responsibilities:**
  - Implement `SendMessageTimeout(FindWindow("Progman", null), 0x052C, ...)` to spawn `WorkerW`.
  - Traverse top-level windows (`EnumWindows`) to locate the correct `WorkerW` instance beneath `SHELLDLL_DefView`.
  - Manage parent-child relationship via `SetParent(wallpaper_hwnd, workerw_hwnd)`.
  - Handle window resizing, monitor repositioning, and ensuring desktop icons and context menus sit naturally on top of the video without input interference.
* **Deliverables:** `WallpaperWindowHost.cs`, `Win32Native.cs` (P/Invoke wrappers), window hook lifecycle controller.

### 3. Video Engine Agent (`agent-video-engine`)
* **Objective:** Ensure ultra-low CPU/GPU playback of arbitrary MP4 video files with hardware-accelerated decoding and seamless looping.
* **Key Responsibilities:**
  - Integrate Windows Media Foundation (`MediaPlayer` / `IMFMediaEngine`) or `LibVLCSharp` with hardware acceleration (DXVA2 / D3D11).
  - Implement zero-latency gapless looping for MP4s.
  - Implement scale modes: Fill, Fit, Stretch, UniformToFill (Crop).
  - Expose fine-grained playback controls: Play, Pause, Seek, SetRate, SetVolume (mute by default), Unload.
* **Deliverables:** `VideoPlaybackEngine.cs`, `IVideoPlayer.cs`, DX/MF pipeline initialization and texture rendering handlers.

### 4. UI/UX & Frontend Agent (`agent-ui-manager`)
* **Objective:** Build a responsive, modern Windows application interface for managing wallpapers and application settings.
* **Key Responsibilities:**
  - Create the Wallpaper Gallery / Library: Import MP4s, auto-generate thumbnail previews, categorizations, and metadata.
  - Design the Settings Dashboard: General (auto-start, language, theme), Performance (pause on battery, pause when app fullscreen), Multi-Monitor rules.
  - System Tray Utility: Right-click context menu (Pause/Play, Mute, Next, Change Wallpaper, Open Library, Exit).
  - Implement fluent UI styling using WinUI 3 or WPF with Mica/Acrylic material.
* **Deliverables:** `MainWindow.xaml`, `TrayIconController.cs`, `LibraryView.xaml`, UI view models.

### 5. Resource & Power Watcher Agent (`agent-performance-watcher`)
* **Objective:** Guarantee that LivePaper consumes <1% CPU and negligible battery/GPU when the user is working or gaming.
* **Key Responsibilities:**
  - Detect fullscreen apps or games on any active monitor using Win32 API (`GetForegroundWindow`, `GetWindowRect`, monitor intersection checks).
  - Monitor power status: pause playback immediately when switching to battery power (configurable).
  - Monitor system sleep/resume, locking/unlocking states (`WTSRegisterSessionNotification`), pausing on lock and gracefully restoring on wake.
  - Track per-monitor activity to pause only the monitor obscured by a fullscreen window if running multi-monitor setups.
* **Deliverables:** `PerformanceMonitorService.cs`, `FullscreenDetector.cs`, `PowerStateObserver.cs`.

### 6. QA, Compatibility & Diagnostics Agent (`agent-qa-tester`)
* **Objective:** Validate stability across multiple Windows configurations, DPI settings, GPU setups (integrated vs. discrete), and multi-monitor topologies.
* **Key Responsibilities:**
  - Verify wallpaper behavior on DPI scaling changes and display disconnects/reconnects (`WM_DISPLAYCHANGE`).
  - Test edge cases: Windows Explorer crash/restart (`Shell_TrayWnd` recreate, `RegisterWindowMessage("TaskbarCreated")`), forcing wallpaper re-injection into WorkerW.
  - Implement logging system (Serilog/NLog to `%APPDATA%/LivePaper/logs/`).
  - Perform memory leak checks and stress-test long-running video loops (24h+ test).
* **Deliverables:** Automation test suite, diagnostics suite, `CrashReporter.cs`, telemetry/error logging config.

### 7. DevOps & Release Agent (`agent-devops`)
* **Objective:** Ensure seamless installation, auto-start registry setup, lightweight footprint, and reliable application updates.
* **Key Responsibilities:**
  - Configure compilation and build scripts (.NET 8 self-contained trimming vs. framework-dependent).
  - Set up Inno Setup / WiX / MSIX package definitions.
  - Configure auto-start via Registry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) or Task Scheduler.
  - Establish automated GitHub Actions CI/CD for build, test, and artifact release generation.
* **Deliverables:** `setup.iss` / `Package.wxs`, GitHub Actions workflows (`.github/workflows/build.yml`), updater module (`UpdateChecker.cs`).
