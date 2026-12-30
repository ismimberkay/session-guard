# SessionGuard

[![CI](https://github.com/ismimberkay/session-guard/actions/workflows/ci.yml/badge.svg)](https://github.com/ismimberkay/session-guard/actions/workflows/ci.yml)
[![Stack: .NET 6 / WPF](https://img.shields.io/badge/.NET%206-WPF%20%7C%20C%23-512BD4?style=flat-square)](#installation)
[![Storage: Local-Only](https://img.shields.io/badge/Storage-Local--Only-16A34A?style=flat-square)](#data--privacy)
[![Version: v1.0.0](https://img.shields.io/badge/Version-v1.0.0-2563EB?style=flat-square)](https://github.com/ismimberkay/session-guard/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-475569?style=flat-square)](#license)

<p align="center">
  <a href="https://berkaymanci.cloud/"><img src="https://img.shields.io/badge/WEB-berkaymanci.cloud-0F172A?style=for-the-badge&labelColor=1E293B" alt="berkaymanci.cloud" /></a>
  <a href="mailto:contact@berkaymanci.cloud"><img src="https://img.shields.io/badge/MAIL-contact%40berkaymanci.cloud-2563EB?style=for-the-badge&labelColor=1E293B" alt="contact@berkaymanci.cloud" /></a>
</p>

**A Windows desktop tool that periodically snapshots open windows and File Explorer folders—restoring your multi-monitor workspace in one click after power outages or unexpected shutdowns.**

Built with **C#**, **.NET 6**, **WPF**, **WPF-UI 3.0.5**, and native **Win32 / COM APIs**. It runs on 64-bit Windows 10 and Windows 11; all snapshots, settings, and state files are computed and stored locally under `%LocalAppData%\SessionGuard`, working completely offline with no background traffic and connecting to GitHub Releases only when you trigger a manual update check.

> **Quick Start:** Download the standalone `SessionGuard.exe` from [GitHub Releases](https://github.com/ismimberkay/session-guard/releases/latest), or run `dotnet build SessionGuard.csproj -c Release` from source.

---

## Quick Navigation

**For Users:** [Why This App?](#why-this-app) · [Installation](#installation) · [Features](#features) · [Settings & Defaults](#settings--defaults)
**For Developers:** [Data & Privacy](#data--privacy) · [Project Structure](#project-structure) · [Known Limitations](#known-limitations) · [License](#license)

---

## Why This App?

* **Kilobyte snapshots instead of bloated screenshots:** Recording window metadata, executable paths, Explorer folder paths, and placement coordinates takes ~3–5 KB per JSON file and stays bounded by a configurable ring buffer (default: 12 snapshots).
* **Crash-safe unexpected shutdown detection:** Writes every JSON file atomically via a `.tmp` file rename and sets `cleanExit: true` on normal exit or Windows shutdown (`SystemEvents.SessionEnding`). If the next launch sees `cleanExit: false`, the restore screen opens automatically.
* **Exact multi-monitor placement restore:** Reopens selected applications and Explorer folders and applies their previous monitor, coordinates, dimensions, and `Normal`/`Maximized`/`Minimized` state through Win32 `SetWindowPlacement` with `PerMonitorV2` DPI awareness.

---

## Installation

**Requirements:** Windows 10 or Windows 11 (64-bit). Building from source requires the **.NET 6 SDK**. The published self-contained `.exe` requires no installed runtime or admin rights.

1. Clone the repository and build a `Release` binary:

```bash
git clone https://github.com/ismimberkay/session-guard.git
cd session-guard
dotnet build SessionGuard.csproj -c Release
```

2. Or publish a standalone single-file `win-x64` executable (zero external `.dll` or runtime dependencies, ~68 MB compressed):

```bash
dotnet publish SessionGuard.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o dist
```

Windows PowerShell (backtick line continuation):

```bash
dotnet publish SessionGuard.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o dist
```

3. Run `dist\SessionGuard.exe`. Use `--snapshot-now` to capture a single snapshot from CLI and exit, or `--minimized` to start directly in the system tray.

---

## Features

| Area | Capability |
| --- | --- |
| **Window Capture** | Enumerates visible, non-cloaked (`DWMWA_CLOAKED`) top-level windows via `EnumWindows`, resolving `.exe` paths (`QueryFullProcessImageName`), titles, monitor labels, and `WINDOWPLACEMENT` bounds. |
| **Explorer Folders** | Queries `Shell.Application` COM windows by HWND to record exact open File Explorer directory paths (`LocationURL` -> local path). |
| **Ring Buffer Storage** | Saves timestamped `snapshot-yyyy-MM-dd_HH-mm-ss.json` files atomically (`File.Move` over target) and prunes oldest files beyond `MaxSnapshots` (1–100, default: `12`). |
| **Shutdown Detection** | Tracks `cleanExit` in `state.json`. Normal close or `SystemEvents.SessionEnding` marks `true`; power loss leaves `false` and triggers the warning banner on next launch. |
| **One-Click Restore** | Restores checked apps and Explorer folders, polling up to `6 s` (`250 ms` interval) for newly created windows by process name (supporting launcher/Electron handoffs) and applying `SetWindowPlacement`. |
| **Native Fluent UI** | Dark Mica `FluentWindow` (`WPF-UI 3.0.5`) with sidebar navigation (`Oturumlar`, `Ayarlar & Kara Liste`, `JSON Kaydı`), manual backup button, live JSON viewer, and system tray icon. |
| **Single-Instance & Startup** | Named `Mutex` prevents duplicate instances; launching again signals `SessionGuard_ShowWindow_Event` to focus the running window. Startup registry entry self-heals if the `.exe` is moved. |

---

## Settings & Defaults

All settings persist in `%LocalAppData%\SessionGuard\settings.json`:

* **Snapshot interval (`intervalMinutes`):** Default `10` minutes (range `1`–`120`).
* **Ring buffer limit (`maxSnapshots`):** Default `12` snapshots (range `1`–`100`).
* **Start with Windows (`startWithWindows`):** Default `false`. Writes `"<exePath>" --minimized` to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
* **Close button behavior (`closeToExit`):** Default `false` (clicking `X` hides to system tray; enabling exits cleanly with `cleanExit: true`).
* **Process blacklist (`blacklist`):** Defaults to `Taskmgr`, `ApplicationFrameHost`, `LockApp`, `SearchHost`, `ShellExperienceHost`, `StartMenuExperienceHost`, `TextInputHost`, `steamwebhelper`, `SessionGuard`.

---

## Data & Privacy

| Source | Data Provided | Storage |
| --- | --- | --- |
| **Win32 `EnumWindows` / `QueryFullProcessImageName`** | Visible window titles, process names, `.exe` paths, monitor index, `WINDOWPLACEMENT` coordinates | `%LocalAppData%\SessionGuard\snapshots\*.json` |
| **COM `Shell.Application`** | Open File Explorer folder paths | `%LocalAppData%\SessionGuard\snapshots\*.json` |
| **App State & Settings** | `cleanExit` flag, last snapshot filename, interval, ring buffer limit, blacklist | `%LocalAppData%\SessionGuard\state.json`, `settings.json` |
| **GitHub Releases API** (`api.github.com/repos/ismimberkay/session-guard/releases/latest`) | Latest release tag and notes only on manual update check (`8 s` timeout, `512 KB` response cap; release URLs allowlisted to `https://github.com/ismimberkay/session-guard/releases/*`) | None (fetched on demand only) |

| System Access | Why it is needed |
| --- | --- |
| **`HKCU\...\CurrentVersion\Run` (optional)** | Enables or updates "Start with Windows" when toggled on by the user. |
| **Win32 `PROCESS_QUERY_LIMITED_INFORMATION`** | Reads executable paths of open desktop windows without requiring administrator elevation. |
| **`%LocalAppData%\SessionGuard\`** | Stores snapshots, settings, and crash-detection state locally. |

All snapshot and settings data stays on the local machine. SessionGuard works completely offline with no telemetry or background network traffic; it contacts `api.github.com` only when you explicitly run a manual update check.

---

## Project Structure

<details>
<summary><strong>Directory Tree</strong></summary>

```text
session-guard/
├── App.xaml                    # WPF-UI Dark theme & resource dictionaries
├── App.xaml.cs                 # Single-instance mutex, tray icon, timer, shutdown hook
├── LICENSE                     # MIT License
├── SessionGuard.csproj         # .NET 6 WPF + WPF-UI project configuration
├── app.manifest                # PerMonitorV2 DPI awareness manifest
├── Assets/
│   └── app.ico                 # Multi-resolution (16/32/48/256px) unified app & tray icon
├── Models/
│   └── SessionModels.cs        # AppSettings, AppState, SessionSnapshot, WindowEntry
├── Services/
│   ├── NativeMethods.cs        # Win32 P/Invoke declarations (EnumWindows, placement, DWM)
│   ├── SnapshotService.cs      # Open window & Explorer folder capture
│   ├── RestoreService.cs       # Process launch, HWND matching, SetWindowPlacement
│   └── StorageService.cs       # Atomic JSON I/O, ring buffer pruning, startup registry
└── UI/
    ├── MainWindow.xaml         # Native FluentWindow shell (Sessions, Settings, JSON views)
    └── MainWindow.xaml.cs      # View state, restore orchestration, settings & blacklist logic
```

</details>

---

## Known Limitations

* **Windows only:** Relies on WPF, Win32 APIs, `Shell.Application` COM, and the Windows Registry; macOS and Linux are not supported.
* **No in-app unsaved content recovery:** Captures window metadata and folder paths only, not unsaved editor buffers or scroll positions.
* **Elevated (Administrator) windows:** Running as a standard user cannot query or reposition windows launched with administrator privileges due to Windows UIPI.
* **UWP / Microsoft Store apps:** Apps hosted inside `ApplicationFrameHost` are excluded by default because they do not launch cleanly via standard `.exe` paths.
* **Single-instance apps already running:** Apps that focus an existing window instead of opening a new HWND wait out the `6 s` window-detection timeout during restore.

---

## License

MIT — see [LICENSE](LICENSE).
