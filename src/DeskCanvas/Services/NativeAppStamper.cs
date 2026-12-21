using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace DeskCanvas.Services;

/// <summary>
/// 开发者/构建工具：将 <c>deskcanvas-glass-shell.exe</c> 封装为 8 个独立原生应用进程 EXE，
/// 写入各自的 macOS 风格多分辨率图标（<c>RT_GROUP_ICON</c>/<c>RT_ICON</c>）以及中文进程显示名称（<c>VS_VERSION_INFO</c>）。
/// <para>
/// 用法：<c>DeskCanvas.exe --stamp-native-apps &lt;RepoRoot&gt; [--force-icons] [--skip-missing]</c>
/// </para>
/// </summary>
public static class NativeAppStamper
{
    public const string Flag = "--stamp-native-apps";

    private sealed record AppSpec(string Id, string Exe, string DisplayName, string InternalName);

    private static readonly AppSpec[] Apps =
    [
        new("notes",     "DeskCanvas.Notes.exe",     "备忘录",   "DeskCanvas.Notes"),
        new("reminders", "DeskCanvas.Reminders.exe", "提醒事项", "DeskCanvas.Reminders"),
        new("calendar",  "DeskCanvas.Calendar.exe",  "日历",     "DeskCanvas.Calendar"),
        new("clock",     "DeskCanvas.Clock.exe",     "时钟",     "DeskCanvas.Clock"),
        new("weather",   "DeskCanvas.Weather.exe",   "天气",     "DeskCanvas.Weather"),
        new("maps",      "DeskCanvas.Maps.exe",      "地图",     "DeskCanvas.Maps"),
        new("schedule",  "DeskCanvas.Schedule.exe",  "课程表",   "DeskCanvas.Schedule"),
        new("clipboard", "DeskCanvas.Clipboard.exe", "剪贴板",   "DeskCanvas.Clipboard"),
    ];

    private const uint LoadLibraryAsDatafile = 0x00000002;
    private const uint LoadLibraryAsImageResource = 0x00000020;
    private static readonly IntPtr RtIcon = new(3);
    private static readonly IntPtr RtGroupIcon = new(14);
    private static readonly IntPtr RtVersion = new(16);

    private delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpszType, IntPtr lpszName, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BeginUpdateResourceW(string pFileName, [MarshalAs(UnmanagedType.Bool)] bool bDeleteExistingResources);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, byte[] lpData, uint cbData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, string lpName, ushort wLanguage, byte[] lpData, uint cbData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndUpdateResourceW(IntPtr hUpdate, [MarshalAs(UnmanagedType.Bool)] bool fDiscard);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNamesW(IntPtr hModule, IntPtr lpszType, EnumResNameProc lpEnumFunc, IntPtr lParam);

    public static bool IsRequested(string[] args) =>
        args.Any(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        try
        {
            var repoRoot = ResolveRepoRoot(args);
            var forceIcons = args.Any(a => string.Equals(a, "--force-icons", StringComparison.OrdinalIgnoreCase));
            var skipMissing = args.Any(a => string.Equals(a, "--skip-missing", StringComparison.OrdinalIgnoreCase));

            var shellRoot = Path.Combine(repoRoot, "src", "DeskCanvas.GlassShell");
            var iconsDir = Path.Combine(shellRoot, "src-tauri", "icons", "native-apps");
            var sourceShellExe = Path.Combine(shellRoot, "target", "release", "deskcanvas-glass-shell.exe");
            var outputDir = Path.Combine(shellRoot, "target", "release", "NativeApps");

            Directory.CreateDirectory(iconsDir);

            // 1. 生成 macOS 风格剪贴板图标（如缺失或要求强刷）
            var clipboardPng = Path.Combine(iconsDir, "clipboard.png");
            if (forceIcons || !File.Exists(clipboardPng))
            {
                GenerateClipboardIconPng(clipboardPng);
            }

            // 2. 将已有 PNG 转为多分辨率 .ico
            var available = new List<AppSpec>();
            foreach (var app in Apps)
            {
                var pngPath = Path.Combine(iconsDir, $"{app.Id}.png");
                var icoPath = Path.Combine(iconsDir, $"{app.Id}.ico");
                if (!File.Exists(pngPath))
                {
                    if (skipMissing)
                    {
                        Console.WriteLine($"[native-apps] SKIP {app.Exe}: missing {pngPath}");
                        continue;
                    }
                    throw new FileNotFoundException($"Missing native app PNG icon: {pngPath}", pngPath);
                }

                if (forceIcons
                    || !File.Exists(icoPath)
                    || File.GetLastWriteTimeUtc(pngPath) > File.GetLastWriteTimeUtc(icoPath))
                {
                    ConvertPngToMultiResIco(pngPath, icoPath);
                }

                available.Add(app);
            }

            if (!File.Exists(sourceShellExe))
                throw new FileNotFoundException($"Source GlassShell binary not found: {sourceShellExe}", sourceShellExe);

            Directory.CreateDirectory(outputDir);

            // 3. 复制并封装各原生应用独立 EXE
            foreach (var app in available)
            {
                var procName = Path.GetFileNameWithoutExtension(app.Exe);
                foreach (var proc in Process.GetProcessesByName(procName))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    finally { proc.Dispose(); }
                }

                var destExe = Path.Combine(outputDir, app.Exe);
                var icoPath = Path.Combine(iconsDir, $"{app.Id}.ico");
                File.Copy(sourceShellExe, destExe, overwrite: true);
                StampExe(destExe, icoPath, app.DisplayName, app.InternalName, app.Exe);
                Console.WriteLine($"[native-apps] OK {app.Exe} -> {app.DisplayName}");
            }

            // 4. 镜像到 Debug / Release 输出目录（如已存在），便于本地 F5 / dotnet run 直接拉起
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var binDir = Path.Combine(repoRoot, "src", "DeskCanvas", "bin", cfg, "net10.0");
                if (!Directory.Exists(binDir)) continue;
                var mirrorDir = Path.Combine(binDir, "NativeApps");
                Directory.CreateDirectory(mirrorDir);
                foreach (var app in available)
                {
                    File.Copy(
                        Path.Combine(outputDir, app.Exe),
                        Path.Combine(mirrorDir, app.Exe),
                        overwrite: true);
                }
            }

            Console.WriteLine($"[native-apps] Stamped {available.Count} native app EXE(s) into {outputDir}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[native-apps] FAILED: {ex.Message}");
            return 1;
        }
    }

    private static string ResolveRepoRoot(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], Flag, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return Path.GetFullPath(args[i + 1]);
        }

        // 默认向上回溯找到含 src/DeskCanvas.GlassShell 的仓库根
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "DeskCanvas.GlassShell")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return Environment.CurrentDirectory;
    }

    /// <summary>生成 macOS 风格剪贴板图标（512×512 PNG）。</summary>
    public static void GenerateClipboardIconPng(string pngPath)
    {
        const int s = 512;
        using var bmp = new SKBitmap(s, s, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        // 1. 圆角方圆渐变底板（macOS Big Sur / Sequoia 紫靛蓝风格）
        var bgRect = new SKRect(32, 32, s - 32, s - 32);
        using (var bgPaint = new SKPaint { IsAntialias = true })
        {
            bgPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(32, 32),
                new SKPoint(s - 32, s - 32),
                [SKColor.Parse("#6E56FF"), SKColor.Parse("#4F46E5"), SKColor.Parse("#2563EB")],
                [0f, 0.52f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRoundRect(bgRect, 108, 108, bgPaint);
        }

        // 顶部玻璃高光
        using (var glossPaint = new SKPaint { IsAntialias = true })
        {
            glossPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 32),
                new SKPoint(0, 260),
                [new SKColor(255, 255, 255, 76), new SKColor(255, 255, 255, 0)],
                [0f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRoundRect(new SKRect(36, 36, s - 36, 260), 104, 104, glossPaint);
        }

        // 2. 纸张柔影
        using (var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(15, 23, 66, 95),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14),
        })
        {
            canvas.DrawRoundRect(new SKRect(128, 134, 384, 422), 34, 34, shadowPaint);
        }

        // 3. 白色纸张卡片
        var paperRect = new SKRect(126, 122, 386, 412);
        using (var paperPaint = new SKPaint { IsAntialias = true })
        {
            paperPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 122),
                new SKPoint(0, 412),
                [SKColor.Parse("#FFFFFF"), SKColor.Parse("#EEF2FF")],
                [0f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRoundRect(paperRect, 32, 32, paperPaint);
        }

        // 4. 顶部金属夹子
        using (var clipPaint = new SKPaint { IsAntialias = true })
        {
            clipPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 88),
                new SKPoint(0, 160),
                [SKColor.Parse("#F8FAFC"), SKColor.Parse("#CBD5E1")],
                [0f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRoundRect(new SKRect(194, 96, 318, 154), 22, 22, clipPaint);
        }

        using (var clipHolePaint = new SKPaint { IsAntialias = true, Color = SKColor.Parse("#5B4CF5") })
        {
            canvas.DrawCircle(256, 118, 10, clipHolePaint);
        }

        // 5. 纸张内容横线
        using var linePaint = new SKPaint
        {
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = 18,
            Color = SKColor.Parse("#C7D2FE"),
        };
        canvas.DrawLine(172, 212, 340, 212, linePaint);
        canvas.DrawLine(172, 266, 340, 266, linePaint);
        canvas.DrawLine(172, 320, 286, 320, linePaint);

        using var accentPaint = new SKPaint
        {
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = 18,
            Color = SKColor.Parse("#6366F1"),
        };
        canvas.DrawLine(172, 212, 222, 212, accentPaint);

        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(pngPath);
        data.SaveTo(fs);
    }

    /// <summary>将 PNG 转为包含 256/128/64/48/32/16 多分辨率帧的 Windows .ico 文件。</summary>
    public static void ConvertPngToMultiResIco(string pngPath, string icoPath)
    {
        int[] sizes = [256, 128, 64, 48, 32, 16];
        var frames = new List<byte[]>(sizes.Length);

        using (var src = SKBitmap.Decode(pngPath))
        {
            if (src is null)
                throw new InvalidOperationException($"Failed to decode PNG: {pngPath}");

            var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
            foreach (var sz in sizes)
            {
                using var resized = src.Resize(new SKImageInfo(sz, sz, SKColorType.Bgra8888, SKAlphaType.Premul), sampling)
                    ?? throw new InvalidOperationException($"Failed to resize icon to {sz}x{sz}");
                using var img = SKImage.FromBitmap(resized);
                using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
                frames.Add(encoded.ToArray());
            }
        }

        using var fs = File.Create(icoPath);
        using var bw = new BinaryWriter(fs);

        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)sizes.Length);

        var offset = (uint)(6 + 16 * sizes.Length);
        for (var i = 0; i < sizes.Length; i++)
        {
            var sz = sizes[i];
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)frames[i].Length);
            bw.Write(offset);
            offset += (uint)frames[i].Length;
        }

        foreach (var frame in frames)
            bw.Write(frame);
    }

    /// <summary>写入 PE 图标资源（RT_ICON / RT_GROUP_ICON）和中文版本信息（VS_VERSION_INFO）。</summary>
    public static void StampExe(string exePath, string icoPath, string fileDescription, string internalName, string originalFilename)
    {
        var icoBytes = File.ReadAllBytes(icoPath);
        if (icoBytes.Length < 22)
            throw new InvalidOperationException($"Invalid ICO file: {icoPath}");

        var count = BitConverter.ToUInt16(icoBytes, 4);
        var existingGroupNames = DiscoverGroupIconNames(exePath);

        var hUpdate = BeginUpdateResourceW(exePath, false);
        if (hUpdate == IntPtr.Zero)
            throw new InvalidOperationException($"BeginUpdateResourceW failed for {exePath} (err={Marshal.GetLastWin32Error()})");

        var commit = false;
        try
        {
            using (var grpMs = new MemoryStream())
            using (var grpBw = new BinaryWriter(grpMs))
            {
                grpBw.Write((ushort)0);
                grpBw.Write((ushort)1);
                grpBw.Write(count);

                for (ushort i = 0; i < count; i++)
                {
                    var entryOff = 6 + i * 16;
                    var w = icoBytes[entryOff + 0];
                    var h = icoBytes[entryOff + 1];
                    var colorCount = icoBytes[entryOff + 2];
                    var reserved = icoBytes[entryOff + 3];
                    var planes = BitConverter.ToUInt16(icoBytes, entryOff + 4);
                    var bitCount = BitConverter.ToUInt16(icoBytes, entryOff + 6);
                    var bytesInRes = BitConverter.ToUInt32(icoBytes, entryOff + 8);
                    var imgOffset = BitConverter.ToUInt32(icoBytes, entryOff + 12);

                    var iconId = (ushort)(101 + i);
                    var imgData = new byte[bytesInRes];
                    Buffer.BlockCopy(icoBytes, (int)imgOffset, imgData, 0, (int)bytesInRes);

                    if (!UpdateResourceW(hUpdate, RtIcon, new IntPtr(iconId), 1033, imgData, bytesInRes))
                        throw new InvalidOperationException($"UpdateResourceW(RT_ICON) failed: {Marshal.GetLastWin32Error()}");

                    grpBw.Write(w);
                    grpBw.Write(h);
                    grpBw.Write(colorCount);
                    grpBw.Write(reserved);
                    grpBw.Write(planes);
                    grpBw.Write(bitCount);
                    grpBw.Write(bytesInRes);
                    grpBw.Write(iconId);
                }

                var grpBytes = grpMs.ToArray();
                if (existingGroupNames.Count == 0)
                {
                    UpdateResourceW(hUpdate, RtGroupIcon, new IntPtr(1), 1033, grpBytes, (uint)grpBytes.Length);
                }
                else
                {
                    foreach (var gName in existingGroupNames)
                    {
                        if (gName is ushort id)
                        {
                            UpdateResourceW(hUpdate, RtGroupIcon, new IntPtr(id), 1033, grpBytes, (uint)grpBytes.Length);
                            UpdateResourceW(hUpdate, RtGroupIcon, new IntPtr(id), 0, grpBytes, (uint)grpBytes.Length);
                        }
                        else if (gName is string s)
                        {
                            UpdateResourceW(hUpdate, RtGroupIcon, s, 1033, grpBytes, (uint)grpBytes.Length);
                        }
                    }
                }
            }

            var verBytes = BuildVersionInfoBytes(fileDescription, internalName, originalFilename, "DeskCanvas");
            UpdateResourceW(hUpdate, RtVersion, new IntPtr(1), 0x0804, verBytes, (uint)verBytes.Length);
            UpdateResourceW(hUpdate, RtVersion, new IntPtr(1), 0x0409, verBytes, (uint)verBytes.Length);

            commit = true;
        }
        finally
        {
            if (!EndUpdateResourceW(hUpdate, !commit) && commit)
                throw new InvalidOperationException($"EndUpdateResourceW failed for {exePath} (err={Marshal.GetLastWin32Error()})");
        }
    }

    private static List<object> DiscoverGroupIconNames(string exePath)
    {
        var names = new List<object>();
        var hMod = LoadLibraryExW(exePath, IntPtr.Zero, LoadLibraryAsDatafile | LoadLibraryAsImageResource);
        if (hMod == IntPtr.Zero) return names;
        try
        {
            EnumResourceNamesW(hMod, RtGroupIcon, (_, _, namePtr, _) =>
            {
                var raw = namePtr.ToInt64();
                if ((raw & ~0xFFFFL) == 0)
                {
                    names.Add((ushort)raw);
                }
                else
                {
                    var s = Marshal.PtrToStringUni(namePtr);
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

    private static byte[] BuildVersionInfoBytes(string fileDescription, string internalName, string originalFilename, string productName)
    {
        var stringEntries = new List<byte[]>
        {
            BuildStringNode("CompanyName", "DeskCanvas"),
            BuildStringNode("FileDescription", fileDescription),
            BuildStringNode("FileVersion", "1.0.0.0"),
            BuildStringNode("InternalName", internalName),
            BuildStringNode("OriginalFilename", originalFilename),
            BuildStringNode("ProductName", productName),
            BuildStringNode("ProductVersion", "1.0.0.0"),
        };

        var stringTable = BuildBlock("080404b0", 1, [], stringEntries);
        var stringFileInfo = BuildBlock("StringFileInfo", 1, [], [stringTable]);

        byte[] transVal = [0x04, 0x08, 0xB0, 0x04];
        var varNode = BuildBlock("Translation", 0, transVal, []);
        var varFileInfo = BuildBlock("VarFileInfo", 1, [], [varNode]);

        byte[] fixedInfo;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(0xFEEF04BDu);
            bw.Write(0x00010000u);
            bw.Write(0x00010000u);
            bw.Write(0x00000000u);
            bw.Write(0x00010000u);
            bw.Write(0x00000000u);
            bw.Write(0x0000003Fu);
            bw.Write(0x00000000u);
            bw.Write(0x00040004u);
            bw.Write(0x00000001u);
            bw.Write(0x00000000u);
            bw.Write(0x00000000u);
            bw.Write(0x00000000u);
            fixedInfo = ms.ToArray();
        }

        return BuildBlock("VS_VERSION_INFO", 0, fixedInfo, [stringFileInfo, varFileInfo]);
    }

    private static byte[] BuildStringNode(string key, string value)
    {
        var valBytes = Encoding.Unicode.GetBytes(value + "\0");
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0);
        bw.Write((ushort)(value.Length + 1));
        bw.Write((ushort)1);
        bw.Write(Encoding.Unicode.GetBytes(key + "\0"));
        Pad4(ms);
        bw.Write(valBytes);
        var res = ms.ToArray();
        BitConverter.GetBytes((ushort)res.Length).CopyTo(res, 0);
        return res;
    }

    private static byte[] BuildBlock(string key, ushort type, byte[] valueBytes, List<byte[]> children)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0);
        bw.Write((ushort)valueBytes.Length);
        bw.Write(type);
        bw.Write(Encoding.Unicode.GetBytes(key + "\0"));
        Pad4(ms);
        if (valueBytes.Length > 0)
        {
            bw.Write(valueBytes);
            Pad4(ms);
        }
        for (var i = 0; i < children.Count; i++)
        {
            bw.Write(children[i]);
            if (i < children.Count - 1) Pad4(ms);
        }
        var res = ms.ToArray();
        BitConverter.GetBytes((ushort)res.Length).CopyTo(res, 0);
        return res;
    }

    private static void Pad4(MemoryStream ms)
    {
        while ((ms.Position % 4) != 0) ms.WriteByte(0);
    }
}
