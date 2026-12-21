<#
.SYNOPSIS
    Builds 8 independent native app .exe processes (Notes, Reminders, Calendar, Clock,
    Weather, Maps, Schedule, Clipboard) by copying deskcanvas-glass-shell.exe and stamping
    each binary with its own macOS icon (RT_GROUP_ICON/RT_ICON) and Chinese FileDescription
    (VS_VERSION_INFO) via DeskCanvas.exe --stamp-native-apps.
    All icon PNGs live directly in src\DeskCanvas.GlassShell\src-tauri\icons\native-apps\
    (100% offline, no network fetch).
#>
[CmdletBinding()]
param(
    [string]$SourceShellExe = "",
    [string]$OutputDir = "",
    [string]$DeskCanvasExe = "",
    [switch]$ForceRegenerateIcons,
    [switch]$SkipMissing
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ShellRoot = Join-Path $RepoRoot "src\DeskCanvas.GlassShell"

$resolvedDeskCanvas = ""
if ($DeskCanvasExe -and (Test-Path $DeskCanvasExe)) {
    $resolvedDeskCanvas = (Resolve-Path $DeskCanvasExe).Path
} else {
    $candidates = @(
        (Join-Path $RepoRoot "src\DeskCanvas\bin\Release\net10.0\DeskCanvas.exe"),
        (Join-Path $RepoRoot "src\DeskCanvas\bin\Debug\net10.0\DeskCanvas.exe")
    )
    $resolvedDeskCanvas = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $resolvedDeskCanvas) {
        Write-Host "==> Building DeskCanvas to run native app stamper..." -ForegroundColor Cyan
        dotnet build (Join-Path $RepoRoot "src\DeskCanvas\DeskCanvas.csproj") -c Release --nologo -v minimal
        if ($LASTEXITCODE -ne 0) { throw "Failed to build DeskCanvas.csproj" }
        $resolvedDeskCanvas = $candidates[0]
    }
}

$stampArgs = @("--stamp-native-apps", $RepoRoot)
if ($SourceShellExe) { $stampArgs += @("--source", (Resolve-Path $SourceShellExe).Path) }
if ($OutputDir) { $stampArgs += @("--output", $OutputDir) }
if ($ForceRegenerateIcons) { $stampArgs += "--force-icons" }
if ($SkipMissing) { $stampArgs += "--skip-missing" }

Write-Host "==> Stamping independent native app EXEs via DeskCanvas..." -ForegroundColor Cyan
$proc = Start-Process -FilePath $resolvedDeskCanvas -ArgumentList $stampArgs -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    throw "DeskCanvas --stamp-native-apps failed with exit code $($proc.ExitCode). Ensure all PNG icons exist in src\DeskCanvas.GlassShell\src-tauri\icons\native-apps\."
}

$nativeOut = if ($OutputDir) { $OutputDir } else { Join-Path $ShellRoot "target\release\NativeApps" }
$built = Get-ChildItem -Path $nativeOut -Filter "DeskCanvas.*.exe" -ErrorAction SilentlyContinue | Sort-Object Name
if (-not $built -or $built.Count -eq 0) {
    throw "No native app EXEs were generated in $nativeOut"
}
foreach ($f in $built) {
    $desc = $f.VersionInfo.FileDescription
    Write-Host "    [OK] $($f.Name) -> $desc" -ForegroundColor Green
}
