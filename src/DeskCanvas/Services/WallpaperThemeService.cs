using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Win32;

namespace DeskCanvas.Services;

/// <summary>
/// Unified desktop wallpaper brightness and dominant chromatic hue sample used for
/// auto light/dark switching and macOS 26/27 adaptive Clear/Dimmed foreground vibrancy.
/// </summary>
public readonly record struct WallpaperPalette(bool IsDark, double AverageLuma, Color DominantColor)
{
    public static WallpaperPalette Default => new(false, 136.0, Color.FromRgb(118, 140, 168));
}

/// <summary>
/// Samples the desktop wallpaper's average luma and dominant chromatic color:
/// - Drives the “跟随壁纸” auto light/dark switch (dark below luma midpoint).
/// - Drives unified wallpaper-tinted “白偏深” foreground ink for Light Clear/Dimmed glass.
/// </summary>
public class WallpaperThemeService : IDisposable
{
    /// <summary>Average luma (0-255) below which the wallpaper counts as dark.</summary>
    private const double DarkLumaThreshold = 128;

    private readonly DispatcherTimer timer;
    private string? resolvedSourceKey;
    private WallpaperPalette palette = WallpaperPalette.Default;
    private bool resolved;
    private bool busy;

    /// <summary>Latest sampled wallpaper palette shared across theme and per-window resolvers.</summary>
    public static WallpaperPalette LatestPalette { get; private set; } = WallpaperPalette.Default;

    /// <summary>Raised on the UI thread when the wallpaper-derived dark flag changes.</summary>
    public event Action<bool>? DarkFlagChanged;

    /// <summary>Raised on the UI thread when the wallpaper luma or dominant color changes.</summary>
    public event Action<WallpaperPalette>? PaletteChanged;

    public WallpaperThemeService()
    {
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += OnTick;
        timer.Start();
    }

    /// <summary>
    /// True when the current desktop wallpaper is dark. Resolves synchronously
    /// when nothing is cached yet.
    /// </summary>
    public bool IsWallpaperDark() => GetPalette().IsDark;

    /// <summary>
    /// Returns the unified wallpaper luma and dominant color. Resolves synchronously
    /// when nothing is cached yet.
    /// </summary>
    public WallpaperPalette GetPalette()
    {
        if (!resolved)
        {
            var source = OperatingSystem.IsWindows() ? GetSource() : (Path: (string?) null, SolidColor: (string?) null);
            resolvedSourceKey = SourceKey(source);
            palette = ComputePalette(source);
            LatestPalette = palette;
            resolved = true;
        }
        return palette;
    }

    /// <summary>
    /// Forces an immediate re-check of the wallpaper brightness and color.
    /// </summary>
    public void RequestCheck() => OnTick(this, EventArgs.Empty);

    private async void OnTick(object? sender, EventArgs e)
    {
        if (busy) return;
        busy = true;
        try
        {
            var source = OperatingSystem.IsWindows() ? GetSource() : (Path: (string?) null, SolidColor: (string?) null);
            var key = SourceKey(source);
            if (resolved && key == resolvedSourceKey) return;

            var next = await Task.Run(() => ComputePalette(source));

            resolvedSourceKey = key;
            resolved = true;
            var prev = palette;
            if (next == prev) return;
            palette = next;
            LatestPalette = next;
            if (next.IsDark != prev.IsDark)
                DarkFlagChanged?.Invoke(next.IsDark);
            PaletteChanged?.Invoke(next);
        }
        catch
        {
            // Unreadable wallpaper (locked file, broken link): keep the last known palette.
        }
        finally
        {
            busy = false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (string? Path, string? SolidColor) GetSource()
    {
        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (File.Exists(transcoded)) return (transcoded, null);

        var path = InteropService.GetWallpaperPath();
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return (path, null);

        var solid = Registry.CurrentUser
            .OpenSubKey(@"Control Panel\Colors")?
            .GetValue("Background") as string;
        return (null, solid);
    }

    private static string SourceKey((string? Path, string? SolidColor) source) =>
        source.Path != null
            ? $"{source.Path}|{new FileInfo(source.Path).LastWriteTimeUtc:O}"
            : $"color:{source.SolidColor}";

    private static WallpaperPalette ComputePalette((string? Path, string? SolidColor) source) =>
        source.Path != null
            ? AnalyzeImage(source.Path)
            : source.SolidColor != null
                ? AnalyzeSolidColor(source.SolidColor)
                : WallpaperPalette.Default;

    /// <summary>
    /// Decodes the wallpaper scaled down to 64px wide and extracts both ITU-R BT.601 average luma
    /// and a saturation-weighted dominant chromatic color (falling back smoothly to average RGB
    /// on grayscale wallpapers).
    /// </summary>
    private static WallpaperPalette AnalyzeImage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bitmap = Bitmap.DecodeToWidth(stream, 64);

        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        if (width <= 0 || height <= 0) return WallpaperPalette.Default;

        var stride = width * 4;
        var buffer = new byte[stride * height];

        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), handle.AddrOfPinnedObject(), buffer.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        double lumaSum = 0;
        double avgR = 0, avgG = 0, avgB = 0;
        double chromaWeightSum = 0, chromaR = 0, chromaG = 0, chromaB = 0;
        int pixelCount = buffer.Length / 4;

        for (var i = 0; i < buffer.Length; i += 4)
        {
            byte b = buffer[i];
            byte g = buffer[i + 1];
            byte r = buffer[i + 2];

            lumaSum += (299 * r + 587 * g + 114 * b) / 1000.0;
            avgR += r;
            avgG += g;
            avgB += b;

            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            double sat = max > 0 ? (max - min) / (double)max : 0.0;
            // Weight mid-luminance chromatic pixels higher so wallpaper hue guides the tint naturally.
            double w = sat * sat;
            if (w > 0.01)
            {
                chromaWeightSum += w;
                chromaR += r * w;
                chromaG += g * w;
                chromaB += b * w;
            }
        }

        double avgLuma = lumaSum / pixelCount;
        byte domR, domG, domB;
        if (chromaWeightSum > pixelCount * 0.015)
        {
            domR = (byte)Math.Clamp(Math.Round(chromaR / chromaWeightSum), 0, 255);
            domG = (byte)Math.Clamp(Math.Round(chromaG / chromaWeightSum), 0, 255);
            domB = (byte)Math.Clamp(Math.Round(chromaB / chromaWeightSum), 0, 255);
        }
        else
        {
            domR = (byte)Math.Clamp(Math.Round(avgR / pixelCount), 0, 255);
            domG = (byte)Math.Clamp(Math.Round(avgG / pixelCount), 0, 255);
            domB = (byte)Math.Clamp(Math.Round(avgB / pixelCount), 0, 255);
        }

        return new WallpaperPalette(
            IsDark: avgLuma < DarkLumaThreshold,
            AverageLuma: avgLuma,
            DominantColor: Color.FromRgb(domR, domG, domB));
    }

    /// <summary>Parses the "r g b" desktop solid color and measures its luma and hue.</summary>
    private static WallpaperPalette AnalyzeSolidColor(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return WallpaperPalette.Default;
        if (!int.TryParse(parts[0], out var r)
            || !int.TryParse(parts[1], out var g)
            || !int.TryParse(parts[2], out var b)) return WallpaperPalette.Default;

        r = Math.Clamp(r, 0, 255);
        g = Math.Clamp(g, 0, 255);
        b = Math.Clamp(b, 0, 255);
        double luma = (299 * r + 587 * g + 114 * b) / 1000.0;
        return new WallpaperPalette(luma < DarkLumaThreshold, luma, Color.FromRgb((byte)r, (byte)g, (byte)b));
    }

    public void Dispose() => timer.Stop();
}
