# Flatten widget architecture:
#   src\Widgets\{macOS\MacOSWidgets, Launcher\Folders, Lifestyle\Music, Utilities\Toolbox}
#   ---> single clean project: src\DeskWidgets\ organized by the 7 real categories + Shared
# Deletes src\Widgets\ completely, removes all MacOS prefixes, shrinks DeskCanvas.sln to 6 projects,
# preserves full backward compatibility with existing layout.json via LegacySubTypes + AssemblyProvider alias.
$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$OldWidgetsRoot = Join-Path $RepoRoot "src\Widgets"
$OldMacDir = Join-Path $OldWidgetsRoot "macOS\MacOSWidgets"
$NewDir = Join-Path $RepoRoot "src\DeskWidgets"

if (-not (Test-Path $OldMacDir)) {
    throw "Source folder not found: $OldMacDir"
}

if (Test-Path $NewDir) {
    Remove-Item -LiteralPath $NewDir -Recurse -Force
}

# Create clean category layout under src\DeskWidgets
$dirs = @(
    "Locales", "Preview", "Shared",
    "Weather", "ClockCalendar", "SystemStatus", "Productivity",
    "Launcher", "Launcher\Services",
    "Lifestyle", "Lifestyle\Services", "Lifestyle\Models",
    "Utilities", "Utilities\Services", "Utilities\Models"
)
foreach ($d in $dirs) {
    New-Item -ItemType Directory -Path (Join-Path $NewDir $d) -Force | Out-Null
}

Write-Host "[1/7] Moving Locales, Preview, AssemblyInfo, and Shared helpers..." -ForegroundColor Cyan
Copy-Item -Path (Join-Path $OldMacDir "AssemblyInfo.cs") -Destination (Join-Path $NewDir "AssemblyInfo.cs") -Force
if (Test-Path (Join-Path $OldMacDir "Locales")) {
    Copy-Item -Path (Join-Path $OldMacDir "Locales\*") -Destination (Join-Path $NewDir "Locales") -Recurse -Force
}
if (Test-Path (Join-Path $OldMacDir "Preview")) {
    Copy-Item -Path (Join-Path $OldMacDir "Preview\*") -Destination (Join-Path $NewDir "Preview") -Recurse -Force
}
Get-ChildItem -LiteralPath (Join-Path $OldMacDir "Helpers") -Filter "*.cs" | ForEach-Object {
    $destName = $_.Name -replace '^MacOS', ''
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $NewDir "Shared\$destName") -Force
}

# Map each widget file to its real category folder
function Resolve-Category([string]$name) {
    $n = $name -replace '^MacOS', ''
    if ($n -match '^(Weather|DailyWeather|SunriseSunset|MoonPhase)') { return "Weather" }
    if ($n -match '^(Clock|WorldClock|Calendar|TimeProgress)')      { return "ClockCalendar" }
    if ($n -match '^(ControlCenter|MultiDashboard|Storage|Batteries|Power)') { return "SystemStatus" }
    if ($n -match '^(Reminders|Notes|NoteSingle|Timetable)')        { return "Productivity" }
    if ($n -match '^(Folder|BigFolder)')                            { return "Launcher" }
    if ($n -match '^(Music|Photo|Map|Hitokoto)')                    { return "Lifestyle" }
    if ($n -match '^(Clipboard|Translator|Calculator)')             { return "Utilities" }
    return "Shared"
}

Write-Host "[2/7] Organizing Views, Models, and Services by category..." -ForegroundColor Cyan
foreach ($sub in @("Views", "Models", "Services")) {
    $srcSub = Join-Path $OldMacDir $sub
    if (-not (Test-Path $srcSub)) { continue }
    Get-ChildItem -LiteralPath $srcSub -Filter "*.cs" | ForEach-Object {
        if ($_.Name -match '^MacOSSearch') { return }
        $cleanName = $_.Name -replace '^MacOS', ''
        $cat = Resolve-Category $cleanName
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $NewDir "$cat\$cleanName") -Force
    }
}

Write-Host "[3/7] Absorbing required Services/Models from Folders, Music, Toolbox..." -ForegroundColor Cyan
$foldersSvc = Join-Path $OldWidgetsRoot "Launcher\Folders\Services"
if (Test-Path $foldersSvc) {
    Copy-Item -Path (Join-Path $foldersSvc "*.cs") -Destination (Join-Path $NewDir "Launcher\Services") -Force
}
$musicSvc = Join-Path $OldWidgetsRoot "Lifestyle\Music\Services"
$musicMod = Join-Path $OldWidgetsRoot "Lifestyle\Music\Models"
if (Test-Path $musicSvc) { Copy-Item -Path (Join-Path $musicSvc "*.cs") -Destination (Join-Path $NewDir "Lifestyle\Services") -Force }
if (Test-Path $musicMod) { Copy-Item -Path (Join-Path $musicMod "*.cs") -Destination (Join-Path $NewDir "Lifestyle\Models") -Force }

$toolsSvc = Join-Path $OldWidgetsRoot "Utilities\Toolbox\Services"
$toolsMod = Join-Path $OldWidgetsRoot "Utilities\Toolbox\Models"
if (Test-Path $toolsSvc) { Copy-Item -Path (Join-Path $toolsSvc "*") -Destination (Join-Path $NewDir "Utilities\Services") -Recurse -Force }
if (Test-Path $toolsMod) { Copy-Item -Path (Join-Path $toolsMod "*.cs") -Destination (Join-Path $NewDir "Utilities\Models") -Force }

# Write clean DeskWidgets.csproj (no zombie project references!)
$csprojContent = @'
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
        <SupportedOSPlatformVersion>10.0.17763.0</SupportedOSPlatformVersion>
        <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
        <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <NoWarn>$(NoWarn);AVLN3001;CA1416</NoWarn>
    </PropertyGroup>

    <ItemGroup>
        <PackageReference Include="Avalonia" PrivateAssets="all" ExcludeAssets="runtime">
            <IncludeAssets>compile; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
        </PackageReference>
        <PackageReference Include="SkiaSharp" PrivateAssets="all" ExcludeAssets="runtime">
            <IncludeAssets>compile; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
        </PackageReference>
        <PackageReference Include="System.Management" />
    </ItemGroup>

    <ItemGroup>
        <ProjectReference Include="..\DeskCanvas\DeskCanvas.csproj">
            <Private>false</Private>
            <ExcludeAssets>runtime</ExcludeAssets>
        </ProjectReference>
        <ProjectReference Include="..\DeskCanvas.Core\DeskCanvas.Core.csproj">
            <Private>false</Private>
            <ExcludeAssets>runtime</ExcludeAssets>
        </ProjectReference>
        <ProjectReference Include="..\DeskCanvas.Runtime\DeskCanvas.Runtime.csproj">
            <Private>false</Private>
            <ExcludeAssets>runtime</ExcludeAssets>
        </ProjectReference>
    </ItemGroup>

    <ItemGroup>
        <EmbeddedResource Update="Locales\Locale.resx">
            <Generator>PublicResXFileCodeGenerator</Generator>
            <LastGenOutput>Locale.Designer.cs</LastGenOutput>
        </EmbeddedResource>
    </ItemGroup>

    <ItemGroup>
        <Compile Update="Locales\Locale.Designer.cs">
            <DesignTime>True</DesignTime>
            <AutoGen>True</AutoGen>
            <DependentUpon>Locale.resx</DependentUpon>
            <Generator>PublicResXFileCodeGenerator</Generator>
        </Compile>
    </ItemGroup>

</Project>
'@
Set-Content -LiteralPath (Join-Path $NewDir "DeskWidgets.csproj") -Value $csprojContent -Encoding UTF8

Write-Host "[4/7] Stripping MacOS prefixes & preserving LegacySubTypes..." -ForegroundColor Cyan
$files = Get-ChildItem -LiteralPath $NewDir -Include "*.cs","*.resx" -Recurse |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

foreach ($f in $files) {
    $text = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8
    $updated = $text -replace '\bMacOSWidgets\b', 'DeskWidgets'
    $updated = $updated -replace '\bMacOS_', 'Widget_'
    $updated = [regex]::Replace($updated, '\bMacOS([A-Z][A-Za-z0-9_]*)', '$1')
    if ($updated -ne $text) {
        Set-Content -LiteralPath $f.FullName -Value $updated -Encoding UTF8 -NoNewline
    }
}

# Preserve LegacySubTypes in AssemblyInfo.cs so existing layout.json widgets load seamlessly
$asmInfoPath = Join-Path $NewDir "AssemblyInfo.cs"
$asmLines = Get-Content -LiteralPath $asmInfoPath -Encoding UTF8
$extraLegacy = @{
    "WeatherForecastView" = "MacOSWeatherForecastView,MacOSWeatherView"
    "ClockIView"          = "MacOSClockIView,MacOSClockView"
    "ClockIIView"         = "MacOSClockIIView,MacOSClockDigitalView"
    "ClockIIIView"        = "MacOSClockIIIView,MacOSClockSquareView"
}
$newAsmLines = foreach ($line in $asmLines) {
    if ($line -match '^\s*\[assembly:\s*WidgetInfo\(typeof\(([A-Za-z0-9_]+)\)') {
        $viewName = $Matches[1]
        $legacyVal = if ($extraLegacy.ContainsKey($viewName)) { $extraLegacy[$viewName] } else { "MacOS$viewName" }
        $cleanLine = [regex]::Replace($line, ',\s*LegacySubTypes\s*=\s*"[^"]*"', '')
        $cleanLine -replace '\)\]$', ", LegacySubTypes = `"$legacyVal`")]"
    } else {
        $line
    }
}
Set-Content -LiteralPath $asmInfoPath -Value ($newAsmLines -join "`r`n") -Encoding UTF8

# Disambiguate model types in the 4 views that also import Tools.Models / Music.Models
$aliases = @{
    "Utilities\TranslatorView.cs" = "using TranslatorModel = DeskWidgets.Models.TranslatorModel;"
    "Utilities\CalculatorView.cs" = "using CalculatorModel = DeskWidgets.Models.CalculatorModel;"
    "Utilities\ClipboardView.cs"  = "using ClipboardModel = DeskWidgets.Models.ClipboardModel;"
    "Lifestyle\MusicView.cs"      = "using MusicModel = DeskWidgets.Models.MusicModel;"
}
foreach ($rel in $aliases.Keys) {
    $fp = Join-Path $NewDir $rel
    if (Test-Path $fp) {
        $c = Get-Content -LiteralPath $fp -Raw -Encoding UTF8
        $aliasLine = $aliases[$rel]
        if ($c -notmatch [regex]::Escape($aliasLine)) {
            $c = $c -replace '(using DeskWidgets\.Models;\r?\n)', "`$1$aliasLine`r`n"
            Set-Content -LiteralPath $fp -Value $c -Encoding UTF8 -NoNewline
        }
    }
}

Write-Host "[5/7] Removing obsolete src\Widgets\ directory & shrinking DeskCanvas.sln to 6 projects..." -ForegroundColor Cyan
Remove-Item -LiteralPath $OldWidgetsRoot -Recurse -Force

$slnContent = @'

Microsoft Visual Studio Solution File, Format Version 12.00
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskCanvas", "DeskCanvas\DeskCanvas.csproj", "{F59DB144-4BA4-48F3-B28C-343413AF0EA4}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskCanvas.Core", "DeskCanvas.Core\DeskCanvas.Core.csproj", "{A3D5510F-046E-4C68-92B8-19401FEA2FB4}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskCanvas.Contracts", "DeskCanvas.Contracts\DeskCanvas.Contracts.csproj", "{F1B1B303-064C-48A2-804D-EDA2530CC295}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskCanvas.Runtime", "DeskCanvas.Runtime\DeskCanvas.Runtime.csproj", "{25DA6606-4706-4ADF-9D1B-F756413A7591}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskCanvas.UI", "DeskCanvas.UI\DeskCanvas.UI.csproj", "{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}"
EndProject
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "DeskWidgets", "DeskWidgets\DeskWidgets.csproj", "{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}"
EndProject
Global
	GlobalSection(SolutionConfigurationPlatforms) = preSolution
		Debug|Any CPU = Debug|Any CPU
		Debug|x64 = Debug|x64
		Debug|x86 = Debug|x86
		Release|Any CPU = Release|Any CPU
		Release|x64 = Release|x64
		Release|x86 = Release|x86
	EndGlobalSection
	GlobalSection(ProjectConfigurationPlatforms) = postSolution
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|x64.ActiveCfg = Debug|x64
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|x64.Build.0 = Debug|x64
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|x86.ActiveCfg = Debug|x86
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Debug|x86.Build.0 = Debug|x86
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|Any CPU.Build.0 = Release|Any CPU
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|x64.ActiveCfg = Release|x64
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|x64.Build.0 = Release|x64
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|x86.ActiveCfg = Release|x86
		{F59DB144-4BA4-48F3-B28C-343413AF0EA4}.Release|x86.Build.0 = Release|x86
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|x64.ActiveCfg = Debug|x64
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|x64.Build.0 = Debug|x64
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|x86.ActiveCfg = Debug|x86
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Debug|x86.Build.0 = Debug|x86
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|Any CPU.Build.0 = Release|Any CPU
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|x64.ActiveCfg = Release|x64
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|x64.Build.0 = Release|x64
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|x86.ActiveCfg = Release|x86
		{A3D5510F-046E-4C68-92B8-19401FEA2FB4}.Release|x86.Build.0 = Release|x86
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|x64.ActiveCfg = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|x64.Build.0 = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|x86.ActiveCfg = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Debug|x86.Build.0 = Debug|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|Any CPU.Build.0 = Release|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|x64.ActiveCfg = Release|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|x64.Build.0 = Release|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|x86.ActiveCfg = Release|Any CPU
		{F1B1B303-064C-48A2-804D-EDA2530CC295}.Release|x86.Build.0 = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|x64.ActiveCfg = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|x64.Build.0 = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|x86.ActiveCfg = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Debug|x86.Build.0 = Debug|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|Any CPU.Build.0 = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|x64.ActiveCfg = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|x64.Build.0 = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|x86.ActiveCfg = Release|Any CPU
		{25DA6606-4706-4ADF-9D1B-F756413A7591}.Release|x86.Build.0 = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|x64.ActiveCfg = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|x64.Build.0 = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|x86.ActiveCfg = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Debug|x86.Build.0 = Debug|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|Any CPU.Build.0 = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|x64.ActiveCfg = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|x64.Build.0 = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|x86.ActiveCfg = Release|Any CPU
		{9658A7BC-2DCE-44E8-B9DB-5DCC5C059EB4}.Release|x86.Build.0 = Release|Any CPU
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|x64.ActiveCfg = Debug|x64
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|x64.Build.0 = Debug|x64
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|x86.ActiveCfg = Debug|x86
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Debug|x86.Build.0 = Debug|x86
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|Any CPU.Build.0 = Release|Any CPU
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|x64.ActiveCfg = Release|x64
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|x64.Build.0 = Release|x64
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|x86.ActiveCfg = Release|x86
		{A8C4E210-7B3F-4D29-9E11-5C6A8F4D2B90}.Release|x86.Build.0 = Release|x86
	EndGlobalSection
EndGlobal
'@
Set-Content -LiteralPath (Join-Path $RepoRoot "src\DeskCanvas.sln") -Value $slnContent -Encoding UTF8

# Update build-widgets-bundle.ps1 (only DeskWidgets.csproj now!)
$bundleScript = Join-Path $RepoRoot "scripts\build-widgets-bundle.ps1"
if (Test-Path $bundleScript) {
    $bs = Get-Content -LiteralPath $bundleScript -Raw -Encoding UTF8
    $bs = [regex]::Replace($bs, "'MacOSWidgets\.csproj',\s*'Music\.csproj',\s*'Toolbox\.csproj',\s*'Folders\.csproj'", "'DeskWidgets.csproj'")
    $bs = $bs.Replace("'MacOSWidgets.csproj'", "'DeskWidgets.csproj'")
    Set-Content -LiteralPath $bundleScript -Value $bs -Encoding UTF8 -NoNewline
}

# Update GlassShell build-shell.ps1 to export & sync from src\DeskWidgets
$shellScript = Join-Path $RepoRoot "src\DeskCanvas.GlassShell\build-shell.ps1"
if (Test-Path $shellScript) {
    $ss = Get-Content -LiteralPath $shellScript -Raw -Encoding UTF8
    $ss = $ss.Replace('$WidgetsSrc = Join-Path $Root "..\Widgets"', '$WidgetsSrc = Join-Path $Root "..\DeskWidgets"')
    $ss = $ss.Replace('$MacPreviewSrc = Join-Path $WidgetsSrc "macOS\MacOSWidgets\Preview"', '$MacPreviewSrc = Join-Path $WidgetsSrc "Preview"')
    Set-Content -LiteralPath $shellScript -Value $ss -Encoding UTF8 -NoNewline
}

Write-Host "[6/7] Cleaning old widget DLLs from Debug/Release output..." -ForegroundColor Cyan
foreach ($cfg in @("Debug", "Release")) {
    $wDir = Join-Path $RepoRoot "src\DeskCanvas\bin\$cfg\net10.0\Widgets"
    if (Test-Path $wDir) {
        Get-ChildItem -LiteralPath $wDir -Filter "*.dll" | Where-Object {
            $_.Name -notin @("DeskCanvas.Contracts.dll", "DeskCanvas.Runtime.dll", "DeskCanvas.UI.dll", "Markdig.dll", "Microsoft.Windows.SDK.NET.dll", "System.Management.dll", "TimeZoneConverter.dll", "TimeZoneNames.dll", "WinRT.Runtime.dll")
        } | Remove-Item -Force -ErrorAction SilentlyContinue
        foreach ($oldPrefix in @("MacOSWidgets", "Folders", "Music", "Tools")) {
            Get-ChildItem -LiteralPath $wDir -Filter "$oldPrefix.*" -ErrorAction SilentlyContinue | Remove-Item -Force
        }
    }
}

Write-Host "[7/7] Building DeskCanvas.sln & refreshing GlassShell previews..." -ForegroundColor Cyan
dotnet build (Join-Path $RepoRoot "src\DeskCanvas.sln") -c Debug
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& (Join-Path $RepoRoot "src\DeskCanvas.GlassShell\build-shell.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Done! Widget architecture flattened to src\DeskWidgets\ and built cleanly." -ForegroundColor Green
