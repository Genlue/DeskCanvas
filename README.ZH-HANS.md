# DeskCanvas

<img src=".github/images/icon-light.png#gh-light-mode-only" width="120" alt="Logo" align="right">
<img src=".github/images/icon-dark.png#gh-dark-mode-only" width="120" alt="Logo" align="right">

<div align="center">
  <h3>🎨 Windows 下一代 macOS 风格液态玻璃桌面小组件与原生应用套件</h3>
  <p>DeskCanvas 5.0 · 统一 HyperAppleGlass 光学引擎 · GlassDesign（Tauri 2 + Leptos WASM）外壳 · 8 款独立原生应用 · 31 款重制组件</p>
</div>

<h3 align="center">
  <b><a href="https://github.com/Genlue/DeskCanvas/releases">下载 v5.0.6 安装包</a></b> ・
  <a href="https://github.com/Genlue/DeskCanvas/issues">问题反馈</a> ・
  <a href="BUILDING.md">构建说明</a>
</h3>

<div align="center">
  <img src="https://img.shields.io/badge/Version-5.0.6-blue"/>
  <img src="https://img.shields.io/badge/.NET-10.0-blue?logo=dotnet"/>
  <img src="https://img.shields.io/badge/Avalonia-12.1-purple?logo=avaloniaui"/>
  <img src="https://img.shields.io/badge/GlassDesign-Tauri%202%20%2B%20Leptos%20WASM-0078D6"/>
  <img src="https://img.shields.io/badge/Installer-Inno%20Setup-success"/>
</div>

<br />

### 语言版本 / Language
<a href="/README.md"><kbd><img src="https://github.com/yammadev/flag-icons/blob/master/png/US.png?raw=true" height="10" /> English</kbd></a>
<kbd><img src="https://github.com/yammadev/flag-icons/blob/master/png/CN.png?raw=true" height="10" /> 中文 (简体)</kbd>

---

## 🌟 DeskCanvas 5.0 全面革新

> **v5.0.6**：软件更新界面改用 GlassDesign 二级窗口（与设置中心同款玻璃界面，支持下载进度、取消下载、立即安装、跳过此版本与在浏览器中打开）；电量小组件改用事件驱动的蓝牙设备数据源（DeviceWatcher + PnP 电量属性 + BLE GATT 兜底），并包含地图地理编码/路线服务商与驾车瓦片修复、设置窗口最小化恢复、全彩切换首帧时序以及天气小时条对齐与滚动等 v5.0.5 改进。

1. **统一 HyperAppleGlass 液态玻璃引擎**
   - Skia 运行时着色器 + 13-tap mip 降采样，atlas 子着色器缓存消除整屏纹理重传，静态桌面整屏锚定采样 + 拖拽同帧定位，并接入事件驱动 WGC 实时捕获。
2. **全新 GlassDesign 外壳（Tauri 2 + Leptos 0.8 WASM）**
   - 设置中心、组件库、组件属性编辑与菜单全面迁移至 [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) v0.15.0，彻底告别旧版割裂样式。
3. **8 款独立原生桌面应用**
   - 在 `NativeApps\` 下生成独立图标与任务栏标识的可执行文件：**备忘录**、**提醒事项**、**日历**、**时钟**、**天气**、**地图**、**课程表**、**剪贴板**。
4. **31 款统一桌面小组件（`DeskWidgets`）**
   - 从旧版 26 个分散 DLL 收敛为单一高性能 `DeskWidgets` 程序集，覆盖天气、时钟日历、系统状态、效率、启动器、生活与实用工具。
5. **首次使用新手引导向导**
   - 5 步交互式液态玻璃向导：版本亮点（含 v4.x 升级迁移摘要）、外观与材质实时预览、语言与默认城市、精选组件一键上桌、开机自启与快捷键就绪。
6. **v4.14.0 → v5.0.0 自动升级迁移**
   - 首次启动自动备份原有 `layout.json`（`layout.v4-backup-<timestamp>.json`），将可兼容的 v4.x 小组件无缝迁移至 `DeskWidgets` 并生成可读迁移报告。

---

## 🛠️ 从源码构建

### 环境要求
- Windows 10 / 11（x64）
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Rust](https://rustup.rs/)（含 `wasm32-unknown-unknown` 目标）与 `wasm-bindgen-cli`（`0.2.130`）
- 将 [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) 检出至仓库根 `GlassDesign/`（固定提交 `ad6c21c03ac088d481f7f253929eea34b0def8b1`）
- PowerShell 7（`pwsh`）与 Inno Setup 6（打包 Setup 安装包）

### 构建命令
```powershell
git clone https://github.com/Genlue/DeskCanvas.git
cd DeskCanvas
git clone https://github.com/Genlue/GlassDesign.git GlassDesign
git -C GlassDesign checkout ad6c21c03ac088d481f7f253929eea34b0def8b1

# 编译宿主 + GlassShell + 8 款原生应用 + Inno Setup 安装包
pwsh -File ./build.ps1 -Setup -NoPause
```

构建产物：
- `dist/win-x64/DeskCanvas.exe`
- `dist/win-x64/deskcanvas-glass-shell.exe`
- `dist/win-x64/NativeApps/DeskCanvas.*.exe`
- `dist/installer/DeskCanvas-5.0.6-x64-Setup.exe`

---

## 📄 许可证与开源致谢

DeskCanvas 采用 [CC BY-NC-SA 4.0](LICENSE.txt) 协议开源。

| 项目 | 许可证 | 贡献 |
|---|---|---|
| [Genlue/GlassDesign](https://github.com/Genlue/GlassDesign) | MIT | 原生液态玻璃控件库与 Tauri 宿主 |
| [creewick/uWidgets](https://github.com/creewick/uWidgets) | CC BY-NC-SA 4.0 | 原始上游项目 |
| [Kyant0/AndroidLiquidGlass](https://github.com/Kyant0/AndroidLiquidGlass) | Apache-2.0 | 光学折射参考模型 |
| [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) | MIT | 桌面小组件渲染与合成 |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | MIT | 2D 绘图与运行时着色器管线 |
| [Tauri](https://tauri.app/) & [Leptos](https://leptos.dev/) | MIT / Apache-2.0 | GlassShell 设置与原生应用外壳 |
| [Docnet.Core](https://github.com/GowenGit/Docnet.Core) | MIT | 聚光灯 PDF 首页预览 |
