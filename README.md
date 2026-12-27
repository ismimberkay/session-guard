# SessionGuard

Lightweight local-first Windows WPF utility that periodically snapshots open windows and File Explorer folders with multi-monitor coordinates, detects unexpected shutdowns, and restores your session in one click.

## Features

- **Periodic Session Snapshots:** Captures open desktop windows (`.exe` path, title, monitor, coordinates, size, and `Normal`/`Maximized`/`Minimized` state) plus open File Explorer folder paths via `Shell.Application` COM.
- **Zero Storage Bloat:** Writes small JSON snapshots (~3–5 KB each) using atomic `.tmp` rename and enforces a configurable ring buffer limit.
- **Unexpected Shutdown Detection:** Marks `cleanExit: true` on normal exit or Windows shutdown (`SystemEvents.SessionEnding`). If `cleanExit` is `false` on next boot, opens directly to the restore screen.
- **One-Click Multi-Monitor Restore:** Select which applications and folders to reopen and place back onto their previous monitors and coordinates using Win32 `SetWindowPlacement` with `PerMonitorV2` DPI awareness.
- **Native Fluent Desktop UI:** Built with WPF and WPF-UI (dark Mica backdrop, system tray integration, manual backup button, configurable interval/ring buffer, process blacklist, and optional close-to-exit).

## Build

Requires `.NET 6 SDK` on Windows:

```powershell
dotnet build SessionGuard.csproj -c Release
```

### Standalone Single-File `.exe` (No Runtime Required)

```powershell
dotnet publish SessionGuard.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o dist
```

## Data Location

Snapshots, settings, and state are stored locally under `%LocalAppData%\SessionGuard\`.
