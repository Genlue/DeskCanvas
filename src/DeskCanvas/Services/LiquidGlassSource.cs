using System;
using System.Collections.Generic;
using System.Threading;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services.LiquidGlass;

namespace DeskCanvas.Services;

/// <summary>
/// Identity of a cached backdrop atlas: which capture it came from, and the scale it was built at.
/// The snapshot is compared by reference on purpose — every live-sampling tick produces a new
/// snapshot object, and a new capture must rebuild the atlas even when the two frames look alike.
/// </summary>
internal readonly struct GlassSourceKey : IEquatable<GlassSourceKey>
{
    private readonly WallpaperSnapshot wallpaper;
    private readonly float scale;
    private readonly int width;
    private readonly int height;
    private readonly int regionX;
    private readonly int regionY;

    public GlassSourceKey(WallpaperSnapshot wallpaper, float scale, int width, int height,
        int regionX, int regionY)
    {
        this.wallpaper = wallpaper;
        this.scale = scale;
        this.width = width;
        this.height = height;
        this.regionX = regionX;
        this.regionY = regionY;
    }

    public bool Equals(GlassSourceKey other) =>
        ReferenceEquals(wallpaper, other.wallpaper) &&
        width == other.width &&
        height == other.height &&
        regionX == other.regionX &&
        regionY == other.regionY &&
        Math.Abs(scale - other.scale) < 0.001f;

    public override bool Equals(object? obj) => obj is GlassSourceKey other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(wallpaper), width, height,
            regionX, regionY);
}

/// <summary>
/// The shared backdrop atlas the GPU material samples: one sharp level-0 capture plus its packed
/// half-resolution mip levels (see <see cref="LiquidGlassAtlas"/>). There is no CPU Gaussian blur
/// here anymore — the optical kernels select and blend mip levels themselves, so the per-capture
/// round is just a sharp resample and a handful of tiny box reductions.
/// <para>
/// Reference counted because it is created on a worker thread and read on the render thread: the
/// cache holds one reference, every in-flight draw operation holds another, and the bitmap is freed
/// only when the last one goes away.
/// </para>
/// </summary>
internal sealed class GlassSource : IDisposable
{
    private int references = 1;
    private readonly SKBitmap backdrop;

    public GlassSource(SKBitmap backdrop, float scale, int regionX, int regionY,
        SKRect[] levelRects, SKSize baseSize, int lastLevel)
    {
        this.backdrop = backdrop;
        Scale = scale;
        RegionX = regionX;
        RegionY = regionY;
        LevelRects = levelRects;
        BaseSize = baseSize;
        LastLevel = lastLevel;
    }

    /// <summary>The packed mip atlas in desktop space; see <see cref="Scale"/> for the level-0 mapping.</summary>
    public SKBitmap Backdrop => backdrop;

    /// <summary>Level rectangles inside <see cref="Backdrop"/>, in atlas pixels.</summary>
    public SKRect[] LevelRects { get; }

    /// <summary>Pixel size of mip level 0 (the sharp base).</summary>
    public SKSize BaseSize { get; }

    /// <summary>Highest valid mip level index.</summary>
    public int LastLevel { get; }

    /// <summary>Level-0 backdrop texels per render pixel.</summary>
    public float Scale { get; }

    /// <summary>Desktop-space origin of this backdrop (physical pixels).</summary>
    public int RegionX { get; }

    /// <summary>See <see cref="RegionX"/>.</summary>
    public int RegionY { get; }

    // The atlas as a child shader. Built once and reused by every material created against this
    // source: SKBitmap.ToShader mints a new raster image per call, and a fresh image each frame
    // means a fresh 5120×2712 GPU upload per frame while a card is dragged. One shared shader
    // keeps Skia's texture cache hit instead.
    private SKShader? contentShader;
    private readonly object contentGate = new();

    /// <summary>
    /// The atlas child shader for this source, built on first use and valid for the source's
    /// lifetime. Cast to <c>LiquidGlassBackdrop.ContentShader</c> so nobody has to own it.
    /// </summary>
    public SKShader ContentShader
    {
        get
        {
            var existing = Volatile.Read(ref contentShader);
            if (existing != null) return existing;
            lock (contentGate)
            {
                return contentShader ??= backdrop.ToShader(
                    SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }
        }
    }

    public void AddRef() => Interlocked.Increment(ref references);

    public void Dispose()
    {
        if (Interlocked.Decrement(ref references) > 0) return;
        try { contentShader?.Dispose(); } catch { }
        contentShader = null;
        try { backdrop.Dispose(); } catch { }
    }
}

/// <summary>
/// Builds and caches <see cref="GlassSource"/> atlases: one sharp capture plus its packed mip
/// levels per capture, shared by every glass widget on screen. Building the atlas once per capture
/// (rather than per card) is what keeps the live sampling round and the GPU path cheap.
/// </summary>
internal static class LiquidGlassSourceCache
{
    private const float MinBackdropScale = (float)(LiquidGlassSettings.MinBackdropClarity / 100.0);
    private const int Capacity = 3;
    private const long BudgetBytes = 96L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly List<Entry> entries = new();
    private static long cachedBytes;

    private sealed record Entry(GlassSourceKey Key, GlassSource Source);

    private static long BytesOf(GlassSource source) => (long)source.Backdrop.RowBytes * source.Backdrop.Height;

    /// <summary>Number of entries currently held in the shared backdrop cache (for diagnostics and tests).</summary>
    internal static int CachedEntryCount { get { lock (Gate) return entries.Count; } }

    /// <summary>
    /// The shared backdrop atlas for this frame, built when the capture or the sampling scale
    /// changed. The result carries a reference the caller owns and must dispose exactly once.
    /// </summary>
    public static GlassSource? Get(LiquidGlassRenderer.Frame frame, WallpaperSnapshot wallpaper)
    {
        var desktopWidth = frame.DesktopWidth >= 1f ? frame.DesktopWidth : Math.Max(1f, frame.Width);
        var desktopHeight = frame.DesktopHeight >= 1f ? frame.DesktopHeight : Math.Max(1f, frame.Height);

        var glass = frame.Theme.EffectiveGlass;
        var scale = Math.Clamp((float)(glass.BackdropClarity / 100.0), MinBackdropScale, 1f);

        // The frame's own coordinates are physical pixels scaled by PixelScale (the CPU fallback
        // renders large cards at reduced quality). A live patch is still physical pixels, so its
        // extent in frame coordinates is patch.Size * PixelScale — matching DrawWallpaper, which
        // paints the patch at image.Width * PixelScale. Static snapshots already report their
        // extent through the frame's DesktopWidth/Height.
        var pixelScale = frame.PixelScale > 0f && float.IsFinite(frame.PixelScale) ? frame.PixelScale : 1f;
        var patch = wallpaper.LiveCapture ? wallpaper.CachedBitmap : null;
        var sourceWidth = patch != null
            ? Math.Max(1, (int)MathF.Ceiling(patch.Width * pixelScale))
            : (int)desktopWidth;
        var sourceHeight = patch != null
            ? Math.Max(1, (int)MathF.Ceiling(patch.Height * pixelScale))
            : (int)desktopHeight;
        var width = Math.Max(1, (int)MathF.Ceiling(sourceWidth * scale));
        var height = Math.Max(1, (int)MathF.Ceiling(sourceHeight * scale));
        var backdropScale = frame.EffectiveBackdropScale;
        var key = new GlassSourceKey(wallpaper, scale, width, height, wallpaper.RegionX, wallpaper.RegionY);

        GlassSource? built;
        List<GlassSource>? evicted = null;
        lock (Gate)
        {
            foreach (var entry in entries)
            {
                if (!entry.Key.Equals(key)) continue;
                entry.Source.AddRef();
                return entry.Source;
            }

            built = Build(frame, wallpaper, width, height, scale, backdropScale);
            if (built == null) return null;

            entries.Add(new Entry(key, built));
            cachedBytes += BytesOf(built);

            while (entries.Count > Capacity || cachedBytes > BudgetBytes)
            {
                if (entries.Count <= 1) break;
                var oldest = entries[0].Source;
                entries.RemoveAt(0);
                cachedBytes -= BytesOf(oldest);
                (evicted ??= new List<GlassSource>()).Add(oldest);
            }

            DeskCanvas.Runtime.ResourceLedger.Instance.Report("glass.source-cache",
                DeskCanvas.Contracts.ResourceKind.GlassBackdrop, entries.Count, cachedBytes,
                Environment.CurrentManagedThreadId.ToString());

            built.AddRef();
        }

        if (evicted != null)
        {
            foreach (var source in evicted) source.Dispose();
        }
        return built;
    }

    /// <summary>Release every cached source (memory pressure, display change). Callers keep theirs.</summary>
    public static void Clear()
    {
        List<GlassSource> dropped;
        lock (Gate)
        {
            dropped = new List<GlassSource>(entries.Count);
            foreach (var entry in entries) dropped.Add(entry.Source);
            entries.Clear();
            cachedBytes = 0;
            DeskCanvas.Runtime.ResourceLedger.Instance.Report("glass.source-cache",
                DeskCanvas.Contracts.ResourceKind.GlassBackdrop, 0, 0,
                Environment.CurrentManagedThreadId.ToString());
        }
        foreach (var source in dropped) source.Dispose();
    }

    /// <summary>
    /// Builds the shared sharp base at 背景采样精度 and packs its mip levels into one atlas. There
    /// is deliberately no Gaussian blur pass: the shader's distance-dependent LOD reads the mip
    /// levels directly, so the sampling round costs a resample plus ~6 tiny reductions instead of a
    /// full-desktop blur.
    /// </summary>
    private static GlassSource? Build(LiquidGlassRenderer.Frame frame, WallpaperSnapshot wallpaper,
        int width, int height, float scale, float backdropScale)
    {
        SKBitmap? image = wallpaper.CachedBitmap;
        var ownsImage = false;
        if (image == null)
        {
            var bytes = wallpaper.ImageBytes;
            if (bytes == null) return null;
            try
            {
                image = SKBitmap.Decode(bytes);
                ownsImage = image != null;
            }
            catch { return null; }
        }

        SKBitmap? scratch = null;
        SKBitmap? ownedBase = null;
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            SKBitmap baseBitmap;
            if (scale >= 0.999f)
            {
                ownedBase = new SKBitmap(info);
                if (ownedBase.GetPixels() == IntPtr.Zero) return null;
                using var canvas = new SKCanvas(ownedBase);
                canvas.Clear(wallpaper.Background);
                using var paint = new SKPaint { IsAntialias = true };
                canvas.Save();
                canvas.Scale(scale);
                LiquidGlassRenderer.DrawWallpaper(canvas, image!, paint,
                    frame with { DesktopX = 0f, DesktopY = 0f, Scale = backdropScale }, wallpaper);
                canvas.Restore();
                canvas.Flush();
                baseBitmap = ownedBase;
            }
            else
            {
                // Rented scratch: this base never leaves this method; it is copied into the atlas
                // before the pool gets it back.
                scratch = GlassCapture.PatchBitmapPool.Rent(width, height);
                if (scratch.GetPixels() == IntPtr.Zero)
                {
                    GlassCapture.PatchBitmapPool.Return(scratch);
                    scratch = null;
                    return null;
                }

                using var canvas = new SKCanvas(scratch);
                canvas.Clear(wallpaper.Background);
                using var paint = new SKPaint { IsAntialias = true };
                canvas.Save();
                canvas.Scale(scale);
                LiquidGlassRenderer.DrawWallpaper(canvas, image!, paint,
                    frame with { DesktopX = 0f, DesktopY = 0f, Scale = backdropScale }, wallpaper);
                canvas.Restore();
                canvas.Flush();
                baseBitmap = scratch;
            }

            var (atlas, layout) = LiquidGlassAtlas.Build(baseBitmap);
            if (atlas == null || !layout.IsValid) return null;
            var result = new GlassSource(atlas, scale, wallpaper.RegionX, wallpaper.RegionY,
                layout.Rects, layout.BaseSize, layout.LastLevel);
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (scratch != null) GlassCapture.PatchBitmapPool.Return(scratch);
            ownedBase?.Dispose();
            if (ownsImage) image?.Dispose();
        }
    }
}
