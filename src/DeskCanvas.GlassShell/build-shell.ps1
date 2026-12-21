# Build DeskCanvas.GlassShell (Leptos 0.8 WASM + Tauri 2 + GlassDesign v0.15.0)
param(
    [switch]$SkipExport,
    [switch]$SkipNativeApps
)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $Root
try {
    $WidgetsSrc = Join-Path $Root "..\DeskWidgets"
    $MacPreviewSrc = Join-Path $WidgetsSrc "Preview"
    $PreviewDest = Join-Path $Root "ui\dist\previews"

    if (-not $SkipExport) {
        $DeskCanvasExe = @(
            (Join-Path $Root "..\DeskCanvas\bin\Debug\net10.0\DeskCanvas.exe"),
            (Join-Path $Root "..\DeskCanvas\bin\Release\net10.0\DeskCanvas.exe")
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1

        if ($DeskCanvasExe) {
            Write-Host "[0/4] Exporting latest widget preview PNGs via DeskCanvas..." -ForegroundColor Cyan
            $exportProc = Start-Process -FilePath $DeskCanvasExe `
                -ArgumentList @("--export-widget-previews", (Resolve-Path $WidgetsSrc).Path) `
                -Wait -PassThru
            if ($exportProc.ExitCode -ne 0) {
                Write-Warning "Widget preview export exited with code $($exportProc.ExitCode); falling back to existing PNGs."
            }
        } else {
            Write-Warning "DeskCanvas.exe not found in Debug/Release bin; skipping live preview export. Run 'dotnet build src\DeskCanvas.sln' first to refresh previews."
        }
    }

    Write-Host "[1/4] Syncing widget preview PNGs into GlassShell frontendDist..." -ForegroundColor Cyan
    if (Test-Path $PreviewDest) {
        Get-ChildItem -Path $PreviewDest -Filter "*.png" -ErrorAction SilentlyContinue | Remove-Item -Force
    } else {
        New-Item -ItemType Directory -Path $PreviewDest -Force | Out-Null
    }
    if (Test-Path $MacPreviewSrc) {
        $pngs = Get-ChildItem -Path $MacPreviewSrc -Filter "*.png" | Where-Object { $_.Name -notlike "mac-os-*" }
        foreach ($png in $pngs) {
            Copy-Item -Path $png.FullName -Destination (Join-Path $PreviewDest $png.Name) -Force
        }
        Write-Host "    Synced $($pngs.Count) widget preview PNG(s)." -ForegroundColor DarkGray
    }
    $AppIconSrc = Join-Path $Root "src-tauri\icons\icon.ico"
    if (Test-Path $AppIconSrc) {
        Copy-Item -Path $AppIconSrc -Destination (Join-Path $Root "ui\dist\app-icon.ico") -Force
    }

    Write-Host "[2/4] Building Leptos WASM frontend (deskcanvas-glass-ui)..." -ForegroundColor Cyan
    cargo build -p deskcanvas-glass-ui --target wasm32-unknown-unknown --release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "[3/4] Generating wasm-bindgen bundle..." -ForegroundColor Cyan
    wasm-bindgen --target web --no-typescript --remove-name-section --remove-producers-section `
        --out-dir ui/dist/pkg `
        target/wasm32-unknown-unknown/release/deskcanvas_glass_ui.wasm
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "[4/4] Building Tauri 2 host binary (deskcanvas-glass-shell)..." -ForegroundColor Cyan
    cargo build -p deskcanvas-glass-shell --release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $NativeAppsScript = Join-Path $Root "..\..\scripts\build-native-apps.ps1"
    if ((-not $SkipNativeApps) -and (Test-Path $NativeAppsScript)) {
        Write-Host "[5/5] Stamping 8 independent native app EXEs..." -ForegroundColor Cyan
        & $NativeAppsScript -SourceShellExe (Join-Path $Root "target\release\deskcanvas-glass-shell.exe")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    Write-Host "Done! Binary: $Root\target\release\deskcanvas-glass-shell.exe" -ForegroundColor Green
}
finally {
    Pop-Location
}
