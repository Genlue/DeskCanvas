using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Attributes;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Views;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace DeskCanvas.Services;

/// <summary>
/// 开发者工具：把每个组件形态按其 <see cref="WidgetInfoAttribute.PresetSpans"/> 逐尺寸离屏渲染成 PNG，
/// 落到 <c>src/DeskWidgets/Preview/</c>，作为仓库与组件库的可视化预览图。
///
/// <para>
/// 用法（开发机 + 便携模式；参数缺省时取 exe 同级的 Widgets 目录）：
/// <c>DeskCanvas.exe --export-widget-previews &lt;仓库 src/DeskWidgets 路径&gt;</c>
/// </para>
///
/// <para>
/// 口径：1 格 = 96 DIP（默认栅格 = 1920 宽屏的 5%），导出 2× 像素；
/// 底层垫默认多彩壁纸，卡片材质直接调用系统自带的「调暗液态玻璃」
/// （<see cref="ThemePresets.SurfaceTemplates"/> + <see cref="LiquidGlassRenderer.RenderBitmap"/>）
/// 对下方壁纸做真实折射采样；无边框组件（<see cref="IFramelessWidget"/>）直接浮在多彩壁纸上。
/// </para>
/// </summary>
public static class WidgetPreviewExporter
{
    public const string Flag = "--export-widget-previews";

    private const double CellSize = 96;
    private const double Scale = 2;
    private const double StagePad = 24;
    private const double StageCornerRadius = 16;

    /// <summary>联网组件的首个数据帧不是同步就绪的，给它一点时间再截。</summary>
    private const int DataSettleMs = 900;

    /// <summary>每次改尺寸后等一个布局帧，避免截到上一个跨度的布局。</summary>
    private const int LayoutSettleMs = 120;

    /// <summary>系统自带的调暗液态玻璃预设，直接喂给 <see cref="LiquidGlassRenderer"/>。</summary>
    private static readonly Theme DimmedLiquidGlassTheme = (ThemePresets.SurfaceTemplates[1] with
    {
        DarkMode = true,
        Surface = SurfaceStyle.LiquidGlass,
        WidgetStyle = WidgetStyle.Clear,
        DimWidgets = DimWidgetsMode.Always,
    }).NormalizeForSurface();

    public static bool IsRequested(string[] args) =>
        args.Any(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>参数里 <see cref="Flag"/> 后面那一段就是输出根目录；没有则用 exe 的 Widgets 目录。</summary>
    public static string ResolveOutputRoot(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], Flag, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return Path.GetFullPath(args[i + 1]);
        }

        return Const.WidgetsFolder;
    }

    /// <summary>标记当前进程正处于离屏预览图导出模式，便于重型轮询组件跳过耗时采集。</summary>
    public static bool IsExporting { get; private set; }

    public static async Task<int> RunAsync(IServiceProvider services, string outputRoot)
    {
        IsExporting = true;
        var assemblyProvider = services.GetRequiredService<IAssemblyProvider>();
        var factory = services.GetRequiredService<IWidgetFactory<Window, UserControl>>();
        var appSettings = services.GetRequiredService<IAppSettingsProvider>();

        // 预览图和机器上的主题设置解耦：统一按深色（调暗液态玻璃）导出，彼此一致。
        if (Application.Current is { } app) app.RequestedThemeVariant = ThemeVariant.Dark;

        var folders = MapWidgetFolders(outputRoot);
        var radius = appSettings.Get().Dimensions.Radius;
        var margin = appSettings.Get().Dimensions.Margin;
        var written = 0;
        var failed = new List<string>();
        var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 同一尺寸（columns×rows）复用同一张多彩壁纸与对应的真实液态玻璃折射底图，大幅加速导出。
        var stageCache = new Dictionary<(int Columns, int Rows), (Bitmap Wallpaper, Bitmap Glass)>();

        var window = new Window
        {
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            CanResize = false,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Width = 320,
            Height = 320,
            Position = new PixelPoint(-16000, -16000),
        };
        window.Show();

        try
        {
            foreach (var group in assemblyProvider.GetAssemblyInfos(Const.WidgetsFolder))
            {
                var info = group.OrderByDescending(a => a.Version).FirstOrDefault();
                if (info is null) continue;
                if (!string.Equals(info.AssemblyName, "DeskWidgets", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(info.AssemblyName, "MacOSWidgets", StringComparison.OrdinalIgnoreCase)) continue;

                Assembly assembly;
                try
                {
                    assembly = assemblyProvider.LoadAssembly(info.AssemblyName);
                }
                catch (Exception ex)
                {
                    failed.Add($"{info.AssemblyName}: load — {ex.Message}");
                    continue;
                }

                if (!folders.TryGetValue(info.AssemblyName, out var widgetFolder))
                {
                    // 输出目录里可能残留已删除组件的 DLL；没有源码目录就没有可写的位置。
                    continue;
                }

                var previewDir = Path.Combine(widgetFolder, "Preview");
                if (!Directory.Exists(previewDir)) Directory.CreateDirectory(previewDir);

                foreach (var widgetInfo in assembly.GetCustomAttributes<WidgetInfoAttribute>())
                {
                    IReadOnlyList<(int Columns, int Rows)> spans = widgetInfo.PresetSpans.Count > 0
                        ? widgetInfo.PresetSpans
                        : [(widgetInfo.DefaultColumns, widgetInfo.DefaultRows)];

                    UserControl? control = null;
                    try
                    {
                        control = factory.CreateControl(widgetInfo.ViewType);
                        WidgetContentHost.Prepare(control);

                        var frameless = control is IFramelessWidget { IsFrameless: true };
                        var inset = frameless || WidgetContentHost.IsFlush(control) ? 0 : margin;

                        var wallpaperImage = new Image
                        {
                            Stretch = Stretch.Fill,
                            IsHitTestVisible = false,
                        };
                        var glassImage = new Image
                        {
                            Stretch = Stretch.Fill,
                            IsHitTestVisible = false,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            IsVisible = !frameless,
                        };
                        var cardContent = new Border
                        {
                            CornerRadius = frameless ? new CornerRadius(0) : new CornerRadius(radius),
                            ClipToBounds = !frameless,
                            Background = Brushes.Transparent,
                            Padding = new Thickness(inset),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = control,
                        };

                        var stageGrid = new Avalonia.Controls.Grid();
                        stageGrid.Children.Add(wallpaperImage);
                        stageGrid.Children.Add(glassImage);
                        stageGrid.Children.Add(cardContent);

                        var stageFrame = new Border
                        {
                            CornerRadius = new CornerRadius(StageCornerRadius),
                            ClipToBounds = true,
                            Background = Brushes.Transparent,
                            Child = stageGrid,
                        };

                        window.Content = stageFrame;

                        // 让控件挂到可视树上跑完 Loaded、异步取数与首次布局，再截图。
                        await Task.Delay(DataSettleMs);

                        var slug = Slug(widgetInfo.ViewType.Name);
                        foreach (var (columns, rows) in spans)
                        {
                            var cardW = columns * CellSize;
                            var cardH = rows * CellSize;
                            var stageW = cardW + StagePad * 2;
                            var stageH = cardH + StagePad * 2;
                            var path = Path.Combine(previewDir, $"{slug}@{columns}x{rows}.png");
                            try
                            {
                                var (wallpaperBmp, glassBmp) = GetOrCreateStageBitmaps(
                                    stageCache, columns, rows, cardW, cardH, stageW, stageH, radius);

                                wallpaperImage.Source = wallpaperBmp;
                                glassImage.Source = frameless ? null : glassBmp;
                                glassImage.Width = cardW;
                                glassImage.Height = cardH;
                                cardContent.Width = cardW;
                                cardContent.Height = cardH;

                                window.Width = stageW;
                                window.Height = stageH;
                                stageFrame.Width = stageW;
                                stageFrame.Height = stageH;

                                window.UpdateLayout();
                                stageFrame.UpdateLayout();
                                control.InvalidateVisual();
                                await Task.Delay(LayoutSettleMs);

                                using var bitmap = new RenderTargetBitmap(
                                    new PixelSize((int)(stageW * Scale), (int)(stageH * Scale)),
                                    new Vector(96 * Scale, 96 * Scale));
                                bitmap.Render(stageFrame);
                                using (var stream = File.Create(path)) bitmap.Save(stream, new PngBitmapEncoderOptions());
                                written++;
                                stale.Add(path);
                            }
                            catch (Exception ex)
                            {
                                failed.Add($"{info.AssemblyName}/{widgetInfo.ViewType.Name}@{columns}x{rows}: render — {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{info.AssemblyName}/{widgetInfo.ViewType.Name}: host — {ex.Message}");
                    }
                    finally
                    {
                        try { window.Content = null; } catch { }
                        if (control is IDisposable disposable)
                        {
                            try { disposable.Dispose(); } catch { }
                        }
                    }
                }

                if (written > 0 && failed.Count == 0)
                {
                    PruneStalePreviews(previewDir, stale);
                }
            }
        }
        finally
        {
            IsExporting = false;
            try { window.Close(); } catch { }
            foreach (var entry in stageCache.Values)
            {
                try { entry.Wallpaper.Dispose(); } catch { }
                try { entry.Glass.Dispose(); } catch { }
            }
        }

        Console.WriteLine($"[preview-export] wrote {written} PNG(s) under {outputRoot}");
        foreach (var f in failed) Console.WriteLine($"[preview-export] FAILED {f}");
        return failed.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// 为指定跨度生成默认多彩壁纸，并用软件原生的 <see cref="LiquidGlassRenderer.RenderBitmap"/>
    /// 按系统自带的「调暗液态玻璃」材质直接对该壁纸的卡片位置进行真实折射渲染。
    /// </summary>
    private static (Bitmap Wallpaper, Bitmap Glass) GetOrCreateStageBitmaps(
        Dictionary<(int Columns, int Rows), (Bitmap Wallpaper, Bitmap Glass)> cache,
        int columns, int rows,
        double cardW, double cardH,
        double stageW, double stageH,
        double radius)
    {
        if (cache.TryGetValue((columns, rows), out var existing))
            return existing;

        var stagePxW = (int)Math.Round(stageW * Scale);
        var stagePxH = (int)Math.Round(stageH * Scale);
        var cardPxW = (int)Math.Round(cardW * Scale);
        var cardPxH = (int)Math.Round(cardH * Scale);
        var padPx = (float)(StagePad * Scale);

        using var wallpaperSk = CreateColorfulWallpaperBitmap(stagePxW, stagePxH);
        using var snapshot = WallpaperSnapshot.FromBitmap(
            bytes: null,
            background: new SKColor(28, 42, 92),
            bitmap: wallpaperSk,
            style: "10",
            tile: false,
            live: true);

        var frame = new LiquidGlassRenderer.Frame(
            Width: cardPxW,
            Height: cardPxH,
            Scale: (float)Scale,
            Radius: (float)radius,
            DesktopX: padPx,
            DesktopY: padPx,
            DesktopWidth: stagePxW,
            DesktopHeight: stagePxH,
            ScreenX: 0f,
            ScreenY: 0f,
            ScreenWidth: stagePxW,
            ScreenHeight: stagePxH,
            Theme: DimmedLiquidGlassTheme,
            Dark: true,
            SettingsSurface: false,
            PixelScale: 1f,
            Columns: columns,
            Rows: rows,
            BackdropScale: (float)Scale);

        using var glassSk = LiquidGlassRenderer.RenderBitmap(frame, snapshot)
            ?? CreateFallbackBitmap(cardPxW, cardPxH);

        var entry = (ToAvaloniaBitmap(wallpaperSk), ToAvaloniaBitmap(glassSk));
        cache[(columns, rows)] = entry;
        return entry;
    }

    /// <summary>绘制垫在预览图下方的默认多彩壁纸（macOS 风格柔和色彩网格，高光与色块层次充足以凸显液态玻璃折射）。</summary>
    private static SKBitmap CreateColorfulWallpaperBitmap(int width, int height)
    {
        var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);

        using (var basePaint = new SKPaint { IsAntialias = true })
        {
            basePaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                [
                    SKColor.Parse("#1D357A"),
                    SKColor.Parse("#4C2A85"),
                    SKColor.Parse("#195E7A"),
                ],
                [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height, basePaint);
        }

        var diag = MathF.Sqrt(width * width + height * height);
        DrawRadialGlow(canvas, width * 0.14f, height * 0.16f, diag * 0.52f, SKColor.Parse("#F038BDF8"));
        DrawRadialGlow(canvas, width * 0.86f, height * 0.18f, diag * 0.48f, SKColor.Parse("#E8F472B6"));
        DrawRadialGlow(canvas, width * 0.80f, height * 0.86f, diag * 0.50f, SKColor.Parse("#E6FB923C"));
        DrawRadialGlow(canvas, width * 0.18f, height * 0.84f, diag * 0.50f, SKColor.Parse("#E2818CF8"));
        DrawRadialGlow(canvas, width * 0.50f, height * 0.46f, diag * 0.38f, SKColor.Parse("#902DD4BF"));

        return bmp;
    }

    private static void DrawRadialGlow(SKCanvas canvas, float cx, float cy, float radius, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(
            new SKPoint(cx, cy),
            radius,
            [color, color.WithAlpha(0)],
            [0f, 1f],
            SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, canvas.DeviceClipBounds.Width, canvas.DeviceClipBounds.Height, paint);
    }

    private static SKBitmap CreateFallbackBitmap(int width, int height)
    {
        var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(28, 28, 30, 180));
        return bmp;
    }

    private static Bitmap ToAvaloniaBitmap(SKBitmap skBitmap)
    {
        using var image = SKImage.FromBitmap(skBitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());
        return new Bitmap(ms);
    }

    /// <summary>程序集名 → 组件源码目录（目录名与工程名一致，程序集名可能被钉成历史值）。</summary>
    private static Dictionary<string, string> MapWidgetFolders(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return map;

        foreach (var csproj in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(csproj);
            var explicitName = Regex.Match(text, "<AssemblyName>([^<]+)</AssemblyName>");
            var assemblyName = explicitName.Success
                ? explicitName.Groups[1].Value.Trim()
                : Path.GetFileNameWithoutExtension(csproj);
            map[assemblyName] = Path.GetDirectoryName(csproj)!;
        }

        return map;
    }

    /// <summary>删掉本次没产出对应形态的旧图，避免改过 presetSpans 后留下幽灵文件。</summary>
    private static void PruneStalePreviews(string previewDir, HashSet<string> keep)
    {
        if (!Directory.Exists(previewDir)) return;
        foreach (var png in Directory.EnumerateFiles(previewDir, "*.png"))
        {
            if (!keep.Contains(png)) File.Delete(png);
        }
    }

    /// <summary>ViewType 名 → kebab-case 文件名（AnalogIII → analog-iii，UVIndex → uv-index）。</summary>
    private static string Slug(string typeName)
    {
        var s = Regex.Replace(typeName, "([A-Z]+)([A-Z][a-z])", "$1-$2");
        s = Regex.Replace(s, "(?<=[a-z0-9])([A-Z])", "-$1");
        return s.ToLowerInvariant();
    }
}
