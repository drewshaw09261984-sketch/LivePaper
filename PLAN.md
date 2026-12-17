# PLAN.md

## Project Vision & Architecture Plan: LivePaper

**LivePaper** is a lightweight, performant Windows application that renders MP4 video files seamlessly behind desktop icons as an animated live wallpaper—built as a **single, unified process (LivePaper.exe)**.

---

## 1. Unified Single-Process Architecture

    +---------------------------------------------------------------------------------+
    |                         LIVEPAPER.EXE (Single Process)                          |
    |                                                                                 |
    |  +---------------------------+   +-------------------------------------------+  |
    |  | UI & Tray Manager         |   | Wallpaper Core Engine                     |  |
    |  | - WinUI 3 / WPF Settings  |-->| - Win32 WorkerW Hook (0x052C)               |  |
    |  | - MP4 Library / Gallery   |   | - Direct3D / Media Foundation Video Loop  |  |
    |  | - System Tray Icon        |   | - Fullscreen & Battery Watcher            |  |
    |  +---------------------------+   +-------------------------------------------+  |
    +------------------------------------+--------------------------------------------+
                                         | Win32 Parented (SetParent)
                                         v
    +---------------------------------------------------------------------------------+
    |                         WINDOWS SHELL (Progman / WorkerW)                       |
    |   [ Desktop Icons (SysListView32) ]                                             |
    |   ===================== OVERLAY / TOP OF WORKERW ============================   |
    |   [ LivePaper Video Render Window ]  <-- INJECTED HERE                          |
    |   ===========================================================================   |
    |   [ WorkerW / Wallpaper Canvas ]                                                |
    +---------------------------------------------------------------------------------+

### Why Single-Process?
* **Zero IPC Overhead:** The UI, tray icon, video player, and performance watcher communicate directly in memory without Named Pipes or background services.
* **Lightweight Footprint:** Closing the settings window simply hides it to the system tray while the video thread continues running in the same process with minimal RAM usage.

---

## 2. Technical Stack

* **Language:** C# (.NET 8.0)
* **GUI Framework:** WPF (ModernWpf) or WinUI 3 for native Windows styling and system tray integration.
* **Win32 Interop:** Native P/Invoke (user32.dll, kernel32.dll, dwmapi.dll).
* **Video Playback:** Windows Media Foundation (MediaPlayer / IMFMediaEngine) with DXVA2/D3D11 hardware decoding, or LibVLCSharp for gapless MP4 looping.
* **Storage:** %APPDATA%\LivePaper\config.json and local thumbnail cache.

---

## 3. Core Mechanics

1. **WorkerW Injection:** Sends message 0x052C to Progman, locates the WorkerW window behind SHELLDLL_DefView, and parents a borderless video window inside it.
2. **Multi-Monitor Support:** Detects screens via EnumDisplayMonitors to support Per-Monitor, Span, or Duplicate MP4 playback, updating dynamically on WM_DISPLAYCHANGE.
3. **Smart Auto-Pause:** Monitors GetForegroundWindow and PBT_APMPOWERSTATUSCHANGE to automatically pause GPU decoding when gaming, running fullscreen apps, or switching to battery power.
4. **Explorer Crash Recovery:** Listens for the TaskbarCreated message to re-attach the video window automatically if Windows Explorer restarts.

---

## 4. Definition of Done (DoD)

- [ ] Smooth 60 FPS gapless MP4 looping behind desktop icons on Windows 10 & 11.
- [ ] Less than 2% CPU usage and less than 5% GPU usage via hardware acceleration.
- [ ] Automatic pause on fullscreen apps/games and battery mode.
- [ ] Single .exe footprint hiding cleanly to the system tray.
