<#
.SYNOPSIS
    Builds 8 independent native app .exe processes (Notes, Reminders, Calendar, Clock,
    Weather, Maps, Schedule, Clipboard) by copying deskcanvas-glass-shell.exe and stamping
    each binary with its own macOS icon (RT_GROUP_ICON/RT_ICON) and Chinese FileDescription
    (VS_VERSION_INFO) via DeskCanvas.exe --stamp-native-apps (zero Add-Type / PS version issues).
#>
[CmdletBinding()]
param(
    [string]$SourceShellExe = "",
    [string]$OutputDir = "",
    [switch]$ForceRegenerateIcons,
    [switch]$SkipFetch
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ShellRoot = Join-Path $RepoRoot "src\DeskCanvas.GlassShell"
$IconsDir = Join-Path $ShellRoot "src-tauri\icons\native-apps"

if (-not (Test-Path $IconsDir)) {
    New-Item -ItemType Directory -Path $IconsDir -Force | Out-Null
}

# 1. Auto-fetch missing official macOS 26 Tahoe PNG icons (sparse checkout of only the 6 needed PNGs)
$OfficialMap = @{
    "notes.png"     = "Notes.png"
    "reminders.png" = "Reminders.png"
    "calendar.png"  = "Calendar.png"
    "clock.png"     = "Clock.png"
    "weather.png"   = "Weather.png"
    "maps.png"      = "Maps.png"
}
$MissingOfficial = @()
foreach ($k in $OfficialMap.Keys) {
    if (-not (Test-Path (Join-Path $IconsDir $k))) {
        $MissingOfficial += $OfficialMap[$k]
    }
}
if (-not $SkipFetch -and $MissingOfficial.Count -gt 0) {
    Write-Host "==> Fetching $($MissingOfficial.Count) official macOS PNG icon(s)..." -ForegroundColor Cyan
    $tmpRepo = Join-Path $IconsDir "_macos_icons_sparse"
    $safePath = ($tmpRepo -replace '\\', '/')
    if (Test-Path $tmpRepo) { Remove-Item -LiteralPath $tmpRepo -Recurse -Force }
    git clone --depth 1 --filter=blob:none --no-checkout https://github.com/zagnut531/macOS-26-Icons $tmpRepo
    if ($LASTEXITCODE -eq 0) {
        git -c "safe.directory=$safePath" -C $tmpRepo checkout HEAD -- $MissingOfficial
        foreach ($name in $MissingOfficial) {
            $src = Join-Path $tmpRepo $name
            if (Test-Path $src) {
                Copy-Item -LiteralPath $src -Destination (Join-Path $IconsDir $name.ToLowerInvariant()) -Force
                Write-Host "    Saved $($name.ToLowerInvariant())" -ForegroundColor Green
            }
        }
    }
    if (Test-Path $tmpRepo) {
        Remove-Item -LiteralPath $tmpRepo -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 2. Locate compiled DeskCanvas.exe and run native .NET 10 stamper
$candidates = @(
    (Join-Path $RepoRoot "src\DeskCanvas\bin\Debug\net10.0\DeskCanvas.exe"),
    (Join-Path $RepoRoot "src\DeskCanvas\bin\Release\net10.0\DeskCanvas.exe")
)
$deskCanvasExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $deskCanvasExe) {
    Write-Host "==> Building DeskCanvas to run native app stamper..." -ForegroundColor Cyan
    dotnet build (Join-Path $RepoRoot "src\DeskCanvas\DeskCanvas.csproj") -c Debug --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Failed to build DeskCanvas.csproj" }
    $deskCanvasExe = $candidates[0]
}

$stampArgs = @("--stamp-native-apps", $RepoRoot)
if ($ForceRegenerateIcons) { $stampArgs += "--force-icons" }
if ($SkipFetch) { $stampArgs += "--skip-missing" }

Write-Host "==> Stamping independent native app EXEs via DeskCanvas..." -ForegroundColor Cyan
$proc = Start-Process -FilePath $deskCanvasExe -ArgumentList $stampArgs -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    throw "DeskCanvas --stamp-native-apps failed with exit code $($proc.ExitCode)."
}

$nativeOut = Join-Path $ShellRoot "target\release\NativeApps"
$built = Get-ChildItem -Path $nativeOut -Filter "DeskCanvas.*.exe" -ErrorAction SilentlyContinue | Sort-Object Name
foreach ($f in $built) {
    $desc = $f.VersionInfo.FileDescription
    Write-Host "    [OK] $($f.Name) -> $desc" -ForegroundColor Green
}
