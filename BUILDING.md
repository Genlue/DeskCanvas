# DeskCanvas 5.0 构建说明

## 目录结构

```text
├── Directory.Packages.props       ← 集中 NuGet 包版本管理 (CPM)
├── Directory.Build.props          ← 公共 MSBuild 属性与 DeskWidgets 输出路径
├── build.ps1                      ← 一键构建与打包入口（单文件宿主 + GlassShell + NativeApps + Setup）
├── installer/
│   ├── DeskCanvas.iss             ← Inno Setup 安装脚本（含 GlassShell 与 8 款 NativeApps）
│   └── Package.wxs                ← WiX v5 MSI 备选脚本
├── scripts/
│   ├── build-widgets-bundle.ps1   ← MSBuild 调用的 DeskWidgets 打包脚本
│   ├── build-native-apps.ps1      ← 通过 DeskCanvas --stamp-native-apps  stamping 8 款原生应用
│   └── ensure-pwsh7.ps1           ← PowerShell 7 宿主检查
├── GlassDesign/                   ← 外部依赖（gitignored）：Genlue/GlassDesign @ ad6c21c03ac088d481f7f253929eea34b0def8b1
└── src/
    ├── DeskCanvas.sln
    ├── DeskCanvas/                ← 主程序宿主（Avalonia 12 + .NET 10 + HyperAppleGlass）
    ├── DeskCanvas.Core/           ← 核心契约、配置模型、持久化与加载器
    ├── DeskCanvas.Contracts/      ← 无 UI 共享契约
    ├── DeskCanvas.Runtime/        ← 平台中立共享数据提供器与运行时服务
    ├── DeskCanvas.UI/             ← 公共 Avalonia 控件与设计 Token
    ├── DeskWidgets/               ← 统一 31 款桌面小组件（含 Preview/ 预览图）
    └── DeskCanvas.GlassShell/     ← Tauri 2 + Leptos 0.8 WASM 设置、引导、菜单与 8 款原生应用
```

## 前置工具

- Windows 10 / 11 (x64)
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Rust 工具链 + `wasm32-unknown-unknown` target + `wasm-bindgen-cli` (`0.2.130`)
- PowerShell 7 (`pwsh`)
- Inno Setup 6（仅 `-Setup` 需要）

离线或 CI 环境建议设置：`AVALONIA_TELEMETRY_OPTOUT=1`。

## 常用命令

```powershell
# 完整发布包（DeskCanvas.exe + deskcanvas-glass-shell.exe + NativeApps\*.exe + Setup 安装包）
pwsh -File ./build.ps1 -Setup -NoPause

# 仅重新导出 DeskWidgets 预览图
DeskCanvas.exe --export-widget-previews src\DeskWidgets

# 仅构建 GlassShell WASM 与 Tauri 外壳
pwsh -File ./src/DeskCanvas.GlassShell/build-shell.ps1
```

## 升级与数据迁移

- 数据目录：`%LocalAppData%\DeskCanvas\`（支持 `DESKCANVAS_DATA_FOLDER` 环境变量覆盖）。
- **v4.14.0 → v5.0.0 自动迁移**：首次启动检测到 `layout.json` 含旧版组件程序集名称时，会自动备份至 `layout.v4-backup-<timestamp>.json`，将可兼容组件迁移到 `DeskWidgets`，并生成 `migration-report-v5.json` 供新手引导页展示。
- 首次运行或升级迁移后自动打开 GlassShell 引导窗口（`--mode onboarding`），可通过设置页面随时重新打开。
