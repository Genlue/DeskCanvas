#requires -Version 5.1
<#
.SYNOPSIS
    Generates multi-resolution .ico files and stamps 8 independent native app .exe
    processes from deskcanvas-glass-shell.exe with macOS icons and Chinese PE metadata.
#>
param(
    [string]$SourceShellExe = "",
    [string]$OutputDir = "",
    [switch]$ForceRegenerateIcons,
    [switch]$SkipFetch
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$IconsDir = Join-Path $RepoRoot "src\DeskCanvas.GlassShell\src-tauri\icons\native-apps"
if (-not (Test-Path $IconsDir)) {
    New-Item -ItemType Directory -Path $IconsDir -Force | Out-Null
}

if ([string]::IsNullOrWhiteSpace($SourceShellExe)) {
    $candidates = @(
        (Join-Path $RepoRoot "src\DeskCanvas.GlassShell\target\release\deskcanvas-glass-shell.exe"),
        (Join-Path $RepoRoot "src\DeskCanvas.GlassShell\target\debug\deskcanvas-glass-shell.exe")
    )
    $SourceShellExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot "src\DeskCanvas.GlassShell\target\release\NativeApps"
}

$Apps = @(
    @{ Id = "notes";     Exe = "DeskCanvas.Notes.exe";     DisplayName = "备忘录";   InternalName = "DeskCanvas.Notes" },
    @{ Id = "reminders"; Exe = "DeskCanvas.Reminders.exe"; DisplayName = "提醒事项"; InternalName = "DeskCanvas.Reminders" },
    @{ Id = "calendar";  Exe = "DeskCanvas.Calendar.exe";  DisplayName = "日历";     InternalName = "DeskCanvas.Calendar" },
    @{ Id = "clock";     Exe = "DeskCanvas.Clock.exe";     DisplayName = "时钟";     InternalName = "DeskCanvas.Clock" },
    @{ Id = "weather";   Exe = "DeskCanvas.Weather.exe";   DisplayName = "天气";     InternalName = "DeskCanvas.Weather" },
    @{ Id = "maps";      Exe = "DeskCanvas.Maps.exe";      DisplayName = "地图";     InternalName = "DeskCanvas.Maps" },
    @{ Id = "schedule";  Exe = "DeskCanvas.Schedule.exe";  DisplayName = "课程表";   InternalName = "DeskCanvas.Schedule" },
    @{ Id = "clipboard"; Exe = "DeskCanvas.Clipboard.exe"; DisplayName = "剪贴板";   InternalName = "DeskCanvas.Clipboard" }
)

Add-Type -AssemblyName System.Drawing

if (-not ("DeskCanvas.NativeAppStamper" -as [type])) {
    $drawingRefs = if ($PSVersionTable.PSEdition -eq "Core") {
        $coreDir = Split-Path ([object].Assembly.Location) -Parent
        $drawingDir = Split-Path ([System.Drawing.Bitmap].Assembly.Location) -Parent
        $gdiDlls = Get-ChildItem -Path $drawingDir -Filter "System.Drawing*.dll" -ErrorAction SilentlyContinue |
            ForEach-Object { $_.FullName }
        $winDlls = Get-ChildItem -Path $drawingDir -Filter "System.Private.Windows*.dll" -ErrorAction SilentlyContinue |
            ForEach-Object { $_.FullName }
        $coreDlls = @(
            [object].Assembly.Location,
            (Join-Path $coreDir "System.Runtime.dll"),
            (Join-Path $coreDir "System.Collections.dll"),
            (Join-Path $coreDir "System.Runtime.InteropServices.dll"),
            (Join-Path $coreDir "netstandard.dll"),
            [System.Drawing.Bitmap].Assembly.Location,
            [System.Drawing.RectangleF].Assembly.Location
        ) | Where-Object { $_ -and (Test-Path $_) }
        @($coreDlls + $gdiDlls + $winDlls | Where-Object { $_ } | Select-Object -Unique)
    } else {
        @("System.Drawing")
    }
    Add-Type -ReferencedAssemblies $drawingRefs -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskCanvas
{
    public static class NativeAppStamper
    {
        private const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;
        private const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x00000020;
        private static readonly IntPtr RT_ICON = new IntPtr(3);
        private static readonly IntPtr RT_GROUP_ICON = new IntPtr(14);
        private static readonly IntPtr RT_VERSION = new IntPtr(16);

        private delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpszType, IntPtr lpszName, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumResourceNamesW(IntPtr hModule, IntPtr lpszType, EnumResNameProc lpEnumFunc, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr BeginUpdateResourceW(string pFileName, bool bDeleteExistingResources);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, byte[] lpData, uint cbData);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, string lpName, ushort wLanguage, byte[] lpData, uint cbData);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool EndUpdateResourceW(IntPtr hUpdate, bool fDiscard);

        private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void GenerateClipboardIconPng(string pngPath)
        {
            const int S = 1024;
            using (var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                // macOS squircle body with soft drop shadow
                var body = new RectangleF(100, 100, 824, 824);
                using (var shadowPath = CreateRoundedRect(new RectangleF(100, 122, 824, 824), 192))
                using (var shadowBrush = new SolidBrush(Color.FromArgb(42, 12, 24, 58)))
                {
                    g.FillPath(shadowBrush, shadowPath);
                }

                using (var bodyPath = CreateRoundedRect(body, 192))
                {
                    using (var bgGrad = new LinearGradientPaint(body, Color.FromArgb(255, 96, 94, 242), Color.FromArgb(255, 10, 132, 255)))
                    {
                        g.FillPath(bgGrad.Brush, bodyPath);
                    }

                    // Soft glass top sheen
                    g.SetClip(bodyPath);
                    using (var sheen = new LinearGradientBrush(
                        new RectangleF(100, 100, 824, 420),
                        Color.FromArgb(72, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        LinearGradientMode.Vertical))
                    {
                        g.FillRectangle(sheen, 100, 100, 824, 420);
                    }
                    g.ResetClip();

                    // Inner rim highlight
                    using (var rimPen = new Pen(Color.FromArgb(95, 255, 255, 255), 5f))
                    {
                        g.DrawPath(rimPen, bodyPath);
                    }
                }

                // Back stacked card (translucent glass sheet)
                using (var backCard = CreateRoundedRect(new RectangleF(290, 276, 444, 530), 64))
                using (var backBrush = new SolidBrush(Color.FromArgb(88, 255, 255, 255)))
                {
                    g.FillPath(backBrush, backCard);
                }

                // Main clipboard paper sheet
                var paperRect = new RectangleF(252, 250, 520, 566);
                using (var paperShadow = CreateRoundedRect(new RectangleF(252, 270, 520, 566), 68))
                using (var psBrush = new SolidBrush(Color.FromArgb(46, 8, 20, 54)))
                {
                    g.FillPath(psBrush, paperShadow);
                }

                using (var paperPath = CreateRoundedRect(paperRect, 68))
                using (var paperGrad = new LinearGradientBrush(paperRect, Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 240, 244, 252), LinearGradientMode.Vertical))
                {
                    g.FillPath(paperGrad, paperPath);
                }

                // Metallic brushed clip at top
                var clipRect = new RectangleF(378, 198, 268, 106);
                using (var clipShadow = CreateRoundedRect(new RectangleF(378, 212, 268, 106), 40))
                using (var csBrush = new SolidBrush(Color.FromArgb(44, 15, 23, 42)))
                {
                    g.FillPath(csBrush, clipShadow);
                }
                using (var clipPath = CreateRoundedRect(clipRect, 40))
                using (var clipGrad = new LinearGradientBrush(clipRect, Color.FromArgb(255, 238, 241, 248), Color.FromArgb(255, 186, 194, 210), LinearGradientMode.Vertical))
                {
                    g.FillPath(clipGrad, clipPath);
                    using (var clipBorder = new Pen(Color.FromArgb(140, 255, 255, 255), 3f))
                    {
                        g.DrawPath(clipBorder, clipPath);
                    }
                }
                // Clip notch hole
                using (var holeBrush = new SolidBrush(Color.FromArgb(255, 68, 114, 245)))
                {
                    g.FillEllipse(holeBrush, 492, 224, 40, 40);
                }

                // Content rows inside clipboard sheet (Apple-style colored pills)
                var rows = new Tuple<float, float, Color>[] {
                    Tuple.Create(390f, 360f, Color.FromArgb(255, 10, 132, 255)),
                    Tuple.Create(476f, 310f, Color.FromArgb(255, 94, 92, 230)),
                    Tuple.Create(562f, 340f, Color.FromArgb(255, 142, 142, 147)),
                    Tuple.Create(648f, 230f, Color.FromArgb(255, 174, 174, 178))
                };
                foreach (var row in rows)
                {
                    using (var dotBrush = new SolidBrush(row.Item3))
                    {
                        g.FillEllipse(dotBrush, 326, row.Item1, 34, 34);
                    }
                    using (var linePath = CreateRoundedRect(new RectangleF(382, row.Item1 + 3, row.Item2 - 60, 28), 14))
                    using (var lineBrush = new SolidBrush(Color.FromArgb(215, row.Item3)))
                    {
                        g.FillPath(lineBrush, linePath);
                    }
                }

                bmp.Save(pngPath, ImageFormat.Png);
            }
        }

        private sealed class LinearGradientPaint : IDisposable
        {
            public readonly LinearGradientBrush Brush;
            public LinearGradientPaint(RectangleF rect, Color c1, Color c2)
            {
                Brush = new LinearGradientBrush(rect, c1, c2, 45f);
            }
            public void Dispose() { Brush.Dispose(); }
        }

        public static void ConvertPngToMultiResIco(string pngPath, string icoPath)
        {
            int[] sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var frames = new List<byte[]>();

            using (var src = new Bitmap(pngPath))
            {
                foreach (int sz in sizes)
                {
                    using (var resized = new Bitmap(sz, sz, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(resized))
                    {
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.Clear(Color.Transparent);
                        g.DrawImage(src, new Rectangle(0, 0, sz, sz));

                        using (var ms = new MemoryStream())
                        {
                            resized.Save(ms, ImageFormat.Png);
                            frames.Add(ms.ToArray());
                        }
                    }
                }
            }

            using (var fs = new FileStream(icoPath, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write((ushort)0); // Reserved
                bw.Write((ushort)1); // Type: ICO
                bw.Write((ushort)frames.Count);

                uint offset = (uint)(6 + frames.Count * 16);
                for (int i = 0; i < frames.Count; i++)
                {
                    int sz = sizes[i];
                    bw.Write((byte)(sz >= 256 ? 0 : sz));
                    bw.Write((byte)(sz >= 256 ? 0 : sz));
                    bw.Write((byte)0);  // ColorCount
                    bw.Write((byte)0);  // Reserved
                    bw.Write((ushort)1); // Planes
                    bw.Write((ushort)32); // BitCount
                    bw.Write((uint)frames[i].Length);
                    bw.Write(offset);
                    offset += (uint)frames[i].Length;
                }

                for (int i = 0; i < frames.Count; i++)
                {
                    bw.Write(frames[i]);
                }
            }
        }

        private static byte[] BuildVersionInfoBytes(string fileDescription, string internalName, string originalFilename, string productName)
        {
            var stringEntries = new List<byte[]>();
            stringEntries.Add(BuildStringNode("CompanyName", "DeskCanvas"));
            stringEntries.Add(BuildStringNode("FileDescription", fileDescription));
            stringEntries.Add(BuildStringNode("FileVersion", "1.0.0.0"));
            stringEntries.Add(BuildStringNode("InternalName", internalName));
            stringEntries.Add(BuildStringNode("OriginalFilename", originalFilename));
            stringEntries.Add(BuildStringNode("ProductName", productName));
            stringEntries.Add(BuildStringNode("ProductVersion", "1.0.0.0"));

            // StringTable (080404b0 = Chinese Simplified + Unicode)
            byte[] stringTable = BuildBlock("080404b0", 1, new byte[0], stringEntries);
            byte[] stringFileInfo = BuildBlock("StringFileInfo", 1, new byte[0], new List<byte[]> { stringTable });

            // VarFileInfo -> Translation = 0x0804, 0x04B0
            byte[] transVal = new byte[] { 0x04, 0x08, 0xB0, 0x04 };
            byte[] varNode = BuildBlock("Translation", 0, transVal, new List<byte[]>());
            byte[] varFileInfo = BuildBlock("VarFileInfo", 1, new byte[0], new List<byte[]> { varNode });

            // VS_FIXEDFILEINFO (52 bytes)
            byte[] fixedInfo;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(0xFEEF04BDu); // dwSignature
                bw.Write(0x00010000u); // dwStrucVersion
                bw.Write(0x00010000u); // dwFileVersionMS (1.0)
                bw.Write(0x00000000u); // dwFileVersionLS (0.0)
                bw.Write(0x00010000u); // dwProductVersionMS
                bw.Write(0x00000000u); // dwProductVersionLS
                bw.Write(0x0000003Fu); // dwFileFlagsMask
                bw.Write(0x00000000u); // dwFileFlags
                bw.Write(0x00040004u); // dwFileOS (VOS_NT_WINDOWS32)
                bw.Write(0x00000001u); // dwFileType (VFT_APP)
                bw.Write(0x00000000u); // dwFileSubtype
                bw.Write(0x00000000u); // dwFileDateMS
                bw.Write(0x00000000u); // dwFileDateLS
                fixedInfo = ms.ToArray();
            }

            return BuildBlock("VS_VERSION_INFO", 0, fixedInfo, new List<byte[]> { stringFileInfo, varFileInfo });
        }

        private static byte[] BuildStringNode(string key, string value)
        {
            byte[] valBytes = Encoding.Unicode.GetBytes(value + "\0");
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0); // wLength placeholder
                bw.Write((ushort)(value.Length + 1)); // wValueLength in UTF-16 chars
                bw.Write((ushort)1); // wType = text
                bw.Write(Encoding.Unicode.GetBytes(key + "\0"));
                Pad4(ms);
                bw.Write(valBytes);
                byte[] res = ms.ToArray();
                BitConverter.GetBytes((ushort)res.Length).CopyTo(res, 0);
                return res;
            }
        }

        private static byte[] BuildBlock(string key, ushort type, byte[] valueBytes, List<byte[]> children)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0); // wLength placeholder
                bw.Write((ushort)valueBytes.Length);
                bw.Write(type);
                bw.Write(Encoding.Unicode.GetBytes(key + "\0"));
                Pad4(ms);
                if (valueBytes.Length > 0)
                {
                    bw.Write(valueBytes);
                    Pad4(ms);
                }
                for (int i = 0; i < children.Count; i++)
                {
                    bw.Write(children[i]);
                    if (i < children.Count - 1)
                    {
                        Pad4(ms);
                    }
                }
                byte[] res = ms.ToArray();
                BitConverter.GetBytes((ushort)res.Length).CopyTo(res, 0);
                return res;
            }
        }

        private static void Pad4(MemoryStream ms)
        {
            while ((ms.Position % 4) != 0)
            {
                ms.WriteByte(0);
            }
        }

        private static List<object> DiscoverGroupIconNames(string exePath)
        {
            var names = new List<object>();
            IntPtr hMod = LoadLibraryExW(exePath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
            if (hMod == IntPtr.Zero) return names;
            try
            {
                EnumResourceNamesW(hMod, RT_GROUP_ICON, (hm, t, namePtr, lp) =>
                {
                    long raw = namePtr.ToInt64();
                    if ((raw & ~0xFFFFL) == 0)
                    {
                        names.Add((ushort)raw);
                    }
                    else
                    {
                        string s = Marshal.PtrToStringUni(namePtr);
                        if (!string.IsNullOrEmpty(s)) names.Add(s);
                    }
                    return true;
                }, IntPtr.Zero);
            }
            finally
            {
                FreeLibrary(hMod);
            }
            return names;
        }

        public static void StampExe(string exePath, string icoPath, string fileDescription, string internalName, string originalFilename)
        {
            byte[] icoBytes = File.ReadAllBytes(icoPath);
            if (icoBytes.Length < 22) throw new InvalidOperationException("Invalid ICO file: " + icoPath);

            ushort count = BitConverter.ToUInt16(icoBytes, 4);
            var existingGroupNames = DiscoverGroupIconNames(exePath);

            IntPtr hUpdate = BeginUpdateResourceW(exePath, false);
            if (hUpdate == IntPtr.Zero)
                throw new InvalidOperationException("BeginUpdateResourceW failed for " + exePath + " (err=" + Marshal.GetLastWin32Error() + ")");

            bool commit = false;
            try
            {
                // Build GRPICONDIR + write RT_ICON entries
                using (var grpMs = new MemoryStream())
                using (var grpBw = new BinaryWriter(grpMs))
                {
                    grpBw.Write((ushort)0);
                    grpBw.Write((ushort)1);
                    grpBw.Write(count);

                    for (ushort i = 0; i < count; i++)
                    {
                        int entryOff = 6 + i * 16;
                        byte w = icoBytes[entryOff + 0];
                        byte h = icoBytes[entryOff + 1];
                        byte colorCount = icoBytes[entryOff + 2];
                        byte reserved = icoBytes[entryOff + 3];
                        ushort planes = BitConverter.ToUInt16(icoBytes, entryOff + 4);
                        ushort bitCount = BitConverter.ToUInt16(icoBytes, entryOff + 6);
                        uint bytesInRes = BitConverter.ToUInt32(icoBytes, entryOff + 8);
                        uint imgOffset = BitConverter.ToUInt32(icoBytes, entryOff + 12);

                        ushort iconId = (ushort)(101 + i);
                        byte[] imgData = new byte[bytesInRes];
                        Buffer.BlockCopy(icoBytes, (int)imgOffset, imgData, 0, (int)bytesInRes);

                        if (!UpdateResourceW(hUpdate, RT_ICON, new IntPtr(iconId), 1033, imgData, bytesInRes))
                            throw new InvalidOperationException("UpdateResourceW(RT_ICON) failed: " + Marshal.GetLastWin32Error());

                        grpBw.Write(w);
                        grpBw.Write(h);
                        grpBw.Write(colorCount);
                        grpBw.Write(reserved);
                        grpBw.Write(planes);
                        grpBw.Write(bitCount);
                        grpBw.Write(bytesInRes);
                        grpBw.Write(iconId);
                    }

                    byte[] grpBytes = grpMs.ToArray();
                    if (existingGroupNames.Count == 0)
                    {
                        UpdateResourceW(hUpdate, RT_GROUP_ICON, new IntPtr(1), 1033, grpBytes, (uint)grpBytes.Length);
                    }
                    else
                    {
                        foreach (var gName in existingGroupNames)
                        {
                            if (gName is ushort id)
                            {
                                UpdateResourceW(hUpdate, RT_GROUP_ICON, new IntPtr(id), 1033, grpBytes, (uint)grpBytes.Length);
                                UpdateResourceW(hUpdate, RT_GROUP_ICON, new IntPtr(id), 0, grpBytes, (uint)grpBytes.Length);
                            }
                            else if (gName is string s)
                            {
                                UpdateResourceW(hUpdate, RT_GROUP_ICON, s, 1033, grpBytes, (uint)grpBytes.Length);
                            }
                        }
                    }
                }

                // Stamp VS_VERSION_INFO (FileDescription shows in Task Manager & Properties)
                byte[] verBytes = BuildVersionInfoBytes(fileDescription, internalName, originalFilename, "DeskCanvas");
                UpdateResourceW(hUpdate, RT_VERSION, new IntPtr(1), 0x0804, verBytes, (uint)verBytes.Length);
                UpdateResourceW(hUpdate, RT_VERSION, new IntPtr(1), 0x0409, verBytes, (uint)verBytes.Length);

                commit = true;
            }
            finally
            {
                if (!EndUpdateResourceW(hUpdate, !commit) && commit)
                    throw new InvalidOperationException("EndUpdateResourceW failed for " + exePath + " (err=" + Marshal.GetLastWin32Error() + ")");
            }
        }
    }
}
'@
}

# 1. Ensure custom clipboard.png exists
$ClipboardPng = Join-Path $IconsDir "clipboard.png"
if ($ForceRegenerateIcons -or -not (Test-Path $ClipboardPng)) {
    Write-Host "==> Generating macOS-style clipboard.png..." -ForegroundColor Cyan
    [DeskCanvas.NativeAppStamper]::GenerateClipboardIconPng($ClipboardPng)
}

# 1b. Auto-fetch missing official macOS 26 Tahoe PNG icons (sparse checkout of only the 6 needed PNGs)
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

# 2. Convert available PNG icons to multi-res .ico
$AvailableApps = @()
foreach ($app in $Apps) {
    $pngPath = Join-Path $IconsDir "$($app.Id).png"
    $icoPath = Join-Path $IconsDir "$($app.Id).ico"
    if (-not (Test-Path $pngPath)) {
        if ($SkipFetch) {
            Write-Warning "Skipping $($app.Exe): missing $pngPath (run without -SkipFetch to auto-download)"
            continue
        }
        throw "Missing native app PNG icon: $pngPath"
    }
    if ($ForceRegenerateIcons -or -not (Test-Path $icoPath) -or ((Get-Item $pngPath).LastWriteTimeUtc -gt (Get-Item $icoPath).LastWriteTimeUtc)) {
        Write-Host "    Building $($app.Id).ico from $($app.Id).png..." -ForegroundColor DarkGray
        [DeskCanvas.NativeAppStamper]::ConvertPngToMultiResIco($pngPath, $icoPath)
    }
    $AvailableApps += $app
}

# 3. Copy & stamp 8 independent native app .exe processes
if (-not (Test-Path $SourceShellExe)) {
    throw "Source GlassShell binary not found: $SourceShellExe. Run src\DeskCanvas.GlassShell\build-shell.ps1 first."
}

if (-not (Test-Path $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

Write-Host "==> Building $($AvailableApps.Count) independent native app processes into $OutputDir..." -ForegroundColor Cyan
foreach ($app in $AvailableApps) {
    $procName = [System.IO.Path]::GetFileNameWithoutExtension($app.Exe)
    $running = Get-Process -Name $procName -ErrorAction SilentlyContinue
    if ($running) {
        Stop-Process -Name $procName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 150
    }

    $destExe = Join-Path $OutputDir $app.Exe
    $icoPath = Join-Path $IconsDir "$($app.Id).ico"
    Copy-Item -LiteralPath $SourceShellExe -Destination $destExe -Force
    [DeskCanvas.NativeAppStamper]::StampExe($destExe, $icoPath, $app.DisplayName, $app.InternalName, $app.Exe)
    Write-Host "    [OK] $($app.Exe) -> $($app.DisplayName)" -ForegroundColor Green
}

# Mirror to Debug bin if present so local F5 / dotnet run picks them up immediately
$DebugBinDir = Join-Path $RepoRoot "src\DeskCanvas\bin\Debug\net10.0"
if (Test-Path $DebugBinDir) {
    $DebugNativeDir = Join-Path $DebugBinDir "NativeApps"
    if (-not (Test-Path $DebugNativeDir)) {
        New-Item -ItemType Directory -Path $DebugNativeDir -Force | Out-Null
    }
    foreach ($app in $AvailableApps) {
        Copy-Item -LiteralPath (Join-Path $OutputDir $app.Exe) -Destination (Join-Path $DebugNativeDir $app.Exe) -Force
    }
    Write-Host "==> Mirrored $($AvailableApps.Count) native app EXEs to $DebugNativeDir" -ForegroundColor DarkGray
}
