using System;
using System.Threading;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services.LiquidGlass;

namespace DeskCanvas.Services;

/// <summary>
/// Entry points for the 液态玻璃 material (<see cref="SurfaceStyle.LiquidGlass"/>): the frame
/// descriptor shared with the sampler, the wallpaper-placement painter, and the CPU fallback that
/// delegates to <see cref="LiquidGlassPass"/> (the same HyperAppleGlass optical model the GPU
/// shader runs).
/// </summary>
public static class LiquidGlassRenderer
{
    /// <summary>Sampling for a wallpaper drawn into a backdrop atlas: bilinear with mipmaps.</summary>
    public static readonly SKSamplingOptions WallpaperSampling =
        new(SKFilterMode.Linear, SKMipmapMode.Linear);

    public record Frame(int Width, int Height, float Scale, float Radius,
        float DesktopX, float DesktopY, float DesktopWidth, float DesktopHeight,
        float ScreenX, float ScreenY, float ScreenWidth, float ScreenHeight,
        Theme Theme, bool Dark, bool SettingsSurface = false, float PixelScale = 1,
        int Columns = 0, int Rows = 0, float GlyphOpacity = 1f, float BackdropScale = 0f,
        SKColor? SystemAccent = null)
    {
        public float EffectiveBackdropScale => BackdropScale > 0f ? BackdropScale : Scale;
    }

    /// <summary>
    /// The frame with its desktop origin moved to the snapshot's own patch origin. A full-desktop
    /// snapshot has <c>RegionX/Y = 0</c>, so this is the identity there.
    /// </summary>
    public static Frame RegionFrame(Frame frame, WallpaperSnapshot wallpaper) =>
        wallpaper.RegionX == 0 && wallpaper.RegionY == 0
            ? frame
            : frame with
            {
                DesktopX = frame.DesktopX - wallpaper.RegionX,
                DesktopY = frame.DesktopY - wallpaper.RegionY
            };

    /// <summary>Render one background to PNG. Safe on worker threads.</summary>
    public static byte[] Render(Frame frame, WallpaperSnapshot wallpaper)
    {
        using var bitmap = RenderBitmap(frame, wallpaper);
        if (bitmap == null) return [];
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// Render one background on the CPU: builds the shared sharp mip atlas for the frame and runs
    /// the HyperAppleGlass CPU twin through <see cref="LiquidGlassPass"/>. Safe on worker threads;
    /// the caller owns the result.
    /// </summary>
    public static SKBitmap? RenderBitmap(Frame frame, WallpaperSnapshot wallpaper)
    {
        try
        {
            var source = LiquidGlassSourceCache.Get(frame, wallpaper);
            if (source == null) return null;
            try
            {
                var pixelScale = frame.PixelScale > 0f && float.IsFinite(frame.PixelScale) ? frame.PixelScale : 1f;
                var p = LiquidGlassEffect.BuildParams(frame, source.Scale,
                    regionX: (int)MathF.Round(source.RegionX * pixelScale),
                    regionY: (int)MathF.Round(source.RegionY * pixelScale));
                var shape = LiquidGlassShape.RoundedRect(new SKSize(p.Width, p.Height), p.Radius);
                var backdrop = new LiquidGlassBackdrop(source.Backdrop,
                    new SKPoint(p.SourceOriginX, p.SourceOriginY), p.SourceScale,
                    source.LevelRects, source.BaseSize, source.LastLevel);
                return LiquidGlassPass.RenderBitmap(backdrop, shape, LiquidGlassEffect.ToCoreParams(p),
                    frame.Width, frame.Height);
            }
            finally
            {
                source.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Draws the wallpaper placement for a frame into <paramref name="canvas"/>.</summary>
    public static void DrawWallpaper(SKCanvas canvas, SKBitmap image, SKPaint paint,
        Frame frame, WallpaperSnapshot wallpaper, SKSamplingOptions? sampling = null)
    {
        var glass = frame.Theme.EffectiveGlass;
        var offX = (float)(glass.WallpaperOffsetX * frame.Scale);
        var offY = (float)(glass.WallpaperOffsetY * frame.Scale);

        if (wallpaper.LiveCapture)
        {
            var rect = SKRect.Create(-frame.DesktopX - offX, -frame.DesktopY - offY,
                image.Width * frame.PixelScale, image.Height * frame.PixelScale);
            if (frame.PixelScale > 0f && (frame.DesktopX != 0f || frame.DesktopY != 0f)
                && canvas.GetLocalClipBounds(out var clip) && !clip.IsEmpty)
            {
                var margin = Math.Max(96f, 24f * frame.Scale);
                var wantedLeft = Math.Max(rect.Left, clip.Left - margin);
                var wantedTop = Math.Max(rect.Top, clip.Top - margin);
                var wantedRight = Math.Min(rect.Right, clip.Right + margin);
                var wantedBottom = Math.Min(rect.Bottom, clip.Bottom + margin);
                if (wantedRight > wantedLeft && wantedBottom > wantedTop
                    && (wantedRight - wantedLeft < rect.Width * 0.75f || wantedBottom - wantedTop < rect.Height * 0.75f))
                {
                    var invScale = 1f / frame.PixelScale;
                    var srcLeft = Math.Clamp((int)MathF.Floor((wantedLeft - rect.Left) * invScale), 0, image.Width - 1);
                    var srcTop = Math.Clamp((int)MathF.Floor((wantedTop - rect.Top) * invScale), 0, image.Height - 1);
                    var srcRight = Math.Clamp((int)MathF.Ceiling((wantedRight - rect.Left) * invScale), srcLeft + 1, image.Width);
                    var srcBottom = Math.Clamp((int)MathF.Ceiling((wantedBottom - rect.Top) * invScale), srcTop + 1, image.Height);
                    var srcRect = new SKRect(srcLeft, srcTop, srcRight, srcBottom);
                    var dstRect = SKRect.Create(
                        rect.Left + srcLeft * frame.PixelScale,
                        rect.Top + srcTop * frame.PixelScale,
                        (srcRight - srcLeft) * frame.PixelScale,
                        (srcBottom - srcTop) * frame.PixelScale);
                    DrawMappedBitmap(canvas, image, srcRect, dstRect, paint, sampling);
                    return;
                }
            }
            DrawMappedBitmap(canvas, image, rect, paint, sampling);
            return;
        }

        var style = wallpaper.Style;
        var tile = wallpaper.Tile;
        var x = frame.ScreenX - frame.DesktopX;
        var y = frame.ScreenY - frame.DesktopY;
        var w = frame.ScreenWidth;
        var h = frame.ScreenHeight;
        if (style == "22")
        {
            x = -frame.DesktopX;
            y = -frame.DesktopY;
            w = frame.DesktopWidth;
            h = frame.DesktopHeight;
        }
        if (tile)
        {
            var matrix = SKMatrix.CreateScale(frame.PixelScale, frame.PixelScale);
            matrix.TransX = x - offX;
            matrix.TransY = y - offY;
            using var tiled = image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, matrix);
            using var tiledPaint = new SKPaint { Shader = tiled, ImageFilter = paint.ImageFilter };
            canvas.DrawPaint(tiledPaint);
            return;
        }
        float drawWidth, drawHeight;
        if (style == "2") { drawWidth = w; drawHeight = h; }
        else if (style == "0") { drawWidth = image.Width * frame.PixelScale; drawHeight = image.Height * frame.PixelScale; }
        else
        {
            var ratio = style == "6" ? Math.Min(w / image.Width, h / image.Height) : Math.Max(w / image.Width, h / image.Height);
            drawWidth = image.Width * ratio;
            drawHeight = image.Height * ratio;
        }
        DrawMappedBitmap(canvas, image,
            SKRect.Create(x + (w - drawWidth) / 2 - offX, y + (h - drawHeight) / 2 - offY, drawWidth, drawHeight),
            paint, sampling);
    }

    private static void DrawMappedBitmap(SKCanvas canvas, SKBitmap image, SKRect dest,
        SKPaint paint, SKSamplingOptions? sampling)
    {
        if (sampling is not { } options)
        {
            canvas.DrawBitmap(image, dest, paint);
            return;
        }
        using var snapshot = SKImage.FromBitmap(image);
        canvas.DrawImage(snapshot, dest, options, paint);
    }

    private static void DrawMappedBitmap(SKCanvas canvas, SKBitmap image, SKRect source, SKRect dest,
        SKPaint paint, SKSamplingOptions? sampling)
    {
        if (sampling is not { } options)
        {
            canvas.DrawBitmap(image, source, dest, paint);
            return;
        }
        using var snapshot = SKImage.FromBitmap(image);
        canvas.DrawImage(snapshot, source, dest, options, paint);
    }
}

public sealed class WallpaperLease : IDisposable
{
    private static int liveLeases;
    private static long liveLeaseBytes;

    private int references = 1;
    private readonly SKBitmap? bitmap;
    private readonly bool pooled;

    public WallpaperLease(SKBitmap? bitmap) : this(bitmap, false)
    {
    }

    internal WallpaperLease(SKBitmap? bitmap, bool pooled)
    {
        this.bitmap = bitmap;
        this.pooled = pooled;
        Interlocked.Increment(ref liveLeases);
        if (bitmap is { } leased) Interlocked.Add(ref liveLeaseBytes, (long)leased.RowBytes * leased.Height);
        ReportLeases();
    }

    public SKBitmap? Bitmap => bitmap;

    public void AddRef() => Interlocked.Increment(ref references);

    public void Dispose()
    {
        var remaining = Interlocked.Decrement(ref references);
        if (remaining > 0) return;
        if (remaining < 0) return;

        Interlocked.Decrement(ref liveLeases);
        if (bitmap is { } released)
        {
            Interlocked.Add(ref liveLeaseBytes, -((long)released.RowBytes * released.Height));
            if (pooled) GlassCapture.PatchBitmapPool.Return(released);
            else
            {
                try { released.Dispose(); } catch { }
            }
        }

        ReportLeases();
    }

    private static void ReportLeases() =>
        DeskCanvas.Runtime.ResourceLedger.Instance.Report("glass.wallpaper-lease",
            DeskCanvas.Contracts.ResourceKind.GlassLease,
            Volatile.Read(ref liveLeases), Interlocked.Read(ref liveLeaseBytes),
            Environment.CurrentManagedThreadId.ToString());
}

public record WallpaperSnapshot(
    byte[]? ImageBytes,
    SKColor Background,
    string Style = "10",
    bool Tile = false,
    bool LiveCapture = false) : IDisposable
{
    private static long nextCaptureId;
    private byte[]? _imageBytes = ImageBytes;

    public long CaptureId { get; } = Interlocked.Increment(ref nextCaptureId);

    internal WallpaperLease? Lease { get; init; }

    public SKBitmap? CachedBitmap => Lease?.Bitmap;

    public int RegionX { get; init; }

    public int RegionY { get; init; }

    public static WallpaperSnapshot FromBitmap(byte[]? bytes, SKColor background, SKBitmap? bitmap,
        string style = "10", bool tile = false, bool live = false, int regionX = 0, int regionY = 0,
        bool pooled = false) =>
        new(bytes, background, style, tile, live)
        {
            Lease = bitmap == null ? null : new WallpaperLease(bitmap, pooled),
            RegionX = regionX,
            RegionY = regionY
        };

    public byte[]? ImageBytes
    {
        get
        {
            if (_imageBytes != null) return _imageBytes;
            if (CachedBitmap != null)
            {
                try
                {
                    using var img = SKImage.FromBitmap(CachedBitmap);
                    using var data = img.Encode(SKEncodedImageFormat.Png, 90);
                    _imageBytes = data.ToArray();
                }
                catch { }
            }
            return _imageBytes;
        }
        init => _imageBytes = value;
    }

    public WallpaperSnapshot WithPlacement(string style, bool tile)
    {
        Lease?.AddRef();
        return this with { Style = style, Tile = tile };
    }

    public void AddRef() => Lease?.AddRef();

    public void Dispose() => Lease?.Dispose();

    public string Describe() =>
        $"WallpaperSnapshot(bytes={_imageBytes?.Length ?? 0}, hasBitmap={CachedBitmap != null}, bg=#{Background.Red:X2}{Background.Green:X2}{Background.Blue:X2}, style={Style}, tile={Tile}, live={LiveCapture})";
}
