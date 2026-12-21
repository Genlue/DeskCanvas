# DeskCanvas

<img src=".github/images/icon-light.png#gh-light-mode-only" width="120" alt="Logo" align="right">
<img src=".github/images/icon-dark.png#gh-dark-mode-only" width="120" alt="Logo" align="right">

<div align="center">
  <h3>🎨 Next-Generation macOS-Style Desktop Widgets & Liquid Glass Suite for Windows</h3>
  <p>DeskCanvas 5.0 · Unified HyperAppleGlass Engine · GlassDesign (Tauri 2 + Leptos WASM) Shell · 8 Standalone Native Apps · 31 Unified Widgets</p>
</div>

<h3 align="center">
  <b><a href="https://github.com/Genlue/DeskCanvas/releases">Download v5.0.2 Release</a></b> ・
  <a href="https://github.com/Genlue/DeskCanvas/issues">Report an Issue</a> ・
  <a href="BUILDING.md">Build Guide</a>
</h3>

<div align="center">
  <img src="https://img.shields.io/badge/Version-5.0.2-blue"/>
  <img src="https://img.shields.io/badge/.NET-10.0-blue?logo=dotnet"/>
  <img src="https://img.shields.io/badge/Avalonia-12.1-purple?logo=avaloniaui"/>
  <img src="https://img.shields.io/badge/GlassDesign-Tauri%202%20%2B%20Leptos%20WASM-0078D6"/>
  <img src="https://img.shields.io/badge/Installer-Inno%20Setup-success"/>
</div>

<br />

### Languages
<kbd><img src="https://github.com/yammadev/flag-icons/blob/master/png/US.png?raw=true" height="10" /> English</kbd>
<a href="/README.ZH-HANS.md"><kbd><img src="https://github.com/yammadev/flag-icons/blob/master/png/CN.png?raw=true" height="10" /> 中文 (简体)</kbd></a>

---

## 🌟 What's New in DeskCanvas 5.0

> **v5.0.2**: fixed multi-monitor liquid-glass sampling misalignment (desktop-local capture coordinates, mixed-DPI monitor geometry, and per-screen sampling origins/margins); fixed the v5.0.1 pipe-busy, onboarding-header and global city-search hotfixes; added CalDAV/iCloud calendar writes, 24-hour hourly weather, world-clock city picker, Markdown notes, multi-photo gallery with crop/rotation, Google & Baidu map tiles with IP geolocation, expanded Hitokoto, folder web links & hover zoom, dynamic battery device enumeration, clipboard history limits/actions, and many new clock, calendar, timetable, calculator, music, map and settings options.

1. **Unified HyperAppleGlass Rendering Engine**
   - Native Skia runtime shader optics with 13-tap mip downsampling, cached atlas sub-shaders, static full-screen anchored sampling for instant drag positioning, and event-driven WGC live capture.
2. **GlassDesign Shell (Tauri 2 + Leptos 0.8 WASM)**
   - Completely rebuilt Settings, Widget Gallery, Widget Inspector, and Context Menus powered by [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) v0.15.0.
3. **8 Standalone Native Desktop Apps**
   - Dedicated executables with custom macOS icons and taskbar identity under `NativeApps\`: **Notes**, **Reminders**, **Calendar**, **Clock**, **Weather**, **Maps**, **Schedule**, and **Clipboard**.
4. **31 Unified Widgets (`DeskWidgets`)**
   - Consolidated from 26 legacy plugin DLLs into a single fast, cohesive `DeskWidgets` assembly spanning Weather, Clock & Calendar, System Status, Productivity, Launcher, Lifestyle, and Utilities.
5. **First-Run Onboarding Wizard**
   - Interactive 5-step GlassDesign setup wizard on first launch: appearance & material preview, language & default city, curated widgets placement, startup/shortcut setup, and a built-in migration report when upgrading from v4.x.
6. **Automatic v4.14.0 → v5.0.0 Migration**
   - Automatically backs up existing `layout.json` files (`layout.v4-backup-<timestamp>.json`), migrates compatible v4.x widgets to their `DeskWidgets` equivalents, and records a transparent migration report for any retired v4-only views.

---

## 🛠️ Building from Source

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Rust](https://rustup.rs/) with `wasm32-unknown-unknown` target + `wasm-bindgen-cli` (`0.2.130`)
- [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) checked out at `GlassDesign/` (pinned commit `ad6c21c03ac088d481f7f253929eea34b0def8b1`)
- PowerShell 7 (`pwsh`) and Inno Setup 6 (for `-Setup`)

### Build Commands
```powershell
git clone https://github.com/Genlue/DeskCanvas.git
cd DeskCanvas
git clone https://github.com/Genlue/GlassDesign.git GlassDesign
git -C GlassDesign checkout ad6c21c03ac088d481f7f253929eea34b0def8b1

# Build DeskCanvas + GlassShell + 8 NativeApps + Inno Setup installer
pwsh -File ./build.ps1 -Setup -NoPause
```

Output:
- `dist/win-x64/DeskCanvas.exe`
- `dist/win-x64/deskcanvas-glass-shell.exe`
- `dist/win-x64/NativeApps/DeskCanvas.*.exe`
- `dist/installer/DeskCanvas-5.0.2-x64-Setup.exe`

---

## 📄 License & Credits

DeskCanvas is licensed under the [Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International License (CC BY-NC-SA 4.0)](LICENSE.txt).

| Project | License | Contribution |
|---|---|---|
| [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) | MIT | Native Liquid Glass UI library & Tauri host |
| [creewick/uWidgets](https://github.com/creewick/uWidgets) | CC BY-NC-SA 4.0 | Original upstream project |
| [Kyant0/AndroidLiquidGlass](https://github.com/Kyant0/AndroidLiquidGlass) | Apache-2.0 | Optical refraction reference model |
| [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) | MIT | Desktop widget rendering & composition |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | MIT | 2D graphics & runtime shader pipeline |
| [Tauri](https://tauri.app/) & [Leptos](https://leptos.dev/) | MIT / Apache-2.0 | GlassShell settings & native app runtime |
| [Docnet.Core](https://github.com/GowenGit/Docnet.Core) | MIT | PDF preview rendering in Spotlight |
