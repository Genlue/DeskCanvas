using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using DeskCanvas.Core.Models.Settings;
using SkiaSharp;

namespace DeskCanvas.Services.LiquidGlass;

/// <summary>
/// The packed mip atlas the HyperAppleGlass optical model samples. It mirrors the native
/// <c>13-tap packed mip atlas</c>: level 0 is the sharp backdrop, and each following level is a
/// half-resolution 13-tap reduction packed in a compact strip beside it (below for a wide
/// capture, to the right for a tall one). Sampling is manual trilinear between two adjacent
/// levels so the distance-dependent blur (<c>nativeGlassLod</c>) needs no hardware mip chain.
/// </summary>
public static class LiquidGlassAtlas
{
    /// <summary>Metadata describing how levels are packed into the atlas bitmap.</summary>
    public readonly record struct Layout(SKRect[] Rects, SKSize BaseSize, int LastLevel)
    {
        public bool IsValid => Rects is { Length: > 0 } && BaseSize.Width > 0 && BaseSize.Height > 0;
    }

    /// <summary>
    /// Build an opaque atlas from a sharp base bitmap. <paramref name="baseBitmap"/> is borrowed
    /// and never disposed. The returned atlas owns its pixels and must be disposed by the caller.
    /// </summary>
    public static (SKBitmap Atlas, Layout Layout) Build(SKBitmap baseBitmap)
    {
        ArgumentNullException.ThrowIfNull(baseBitmap);
        var bw = Math.Max(1, baseBitmap.Width);
        var bh = Math.Max(1, baseBitmap.Height);
        var row = bw >= bh;

        var atlasW = row ? bw : bw + Math.Max(bw / 2, 1);
        var atlasH = row ? bh + Math.Max(bh / 2, 1) : bh;

        var rects = new SKRect[LiquidGlassSettings.AtlasLevels];
        for (var i = 0; i < rects.Length; i++)
            rects[i] = new SKRect(0, 0, 1, 1);
        rects[0] = new SKRect(0, 0, bw, bh);

        var lastLevel = 0;
        for (var level = 1; level < rects.Length; level++)
        {
            var prev = rects[level - 1];
            if (prev.Width <= 1 && prev.Height <= 1) break;
            var left = row ? bw - (bw >> (level - 1)) : bw;
            var top = row ? bh : bh - (bh >> (level - 1));
            var right = left + Math.Max(1, (int)prev.Width / 2);
            var bottom = top + Math.Max(1, (int)prev.Height / 2);
            rects[level] = new SKRect(left, top, right, bottom);
            atlasW = Math.Max(atlasW, right);
            atlasH = Math.Max(atlasH, bottom);
            lastLevel = level;
        }

        var atlas = new SKBitmap(new SKImageInfo(atlasW, atlasH, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try
        {
            // WGC hands out mutable, pooled BGRA. Read straight into level zero instead of
            // implicitly snapshotting that bitmap before drawing it onto another full-size one.
            using var pixels = baseBitmap.PeekPixels();
            if (baseBitmap.AlphaType != SKAlphaType.Opaque || pixels == null ||
                !pixels.ReadPixels(atlas.Info.WithSize(bw, bh), atlas.GetPixels(), atlas.RowBytes, 0, 0))
            {
                using var canvas = new SKCanvas(atlas);
                canvas.Clear(SKColors.Black);
                canvas.DrawBitmap(baseBitmap, 0, 0);
            }
            for (int i = 1; i <= lastLevel; i++) Downsample(atlas, rects[i - 1], rects[i]);
            atlas.SetImmutable();
            return (atlas, new Layout(rects, new SKSize(bw, bh), lastLevel));
        }
        catch
        {
            atlas.Dispose();
            throw;
        }
    }

    // v17's offsets are multiples of the OUTPUT texel step. Cache the bilinear centres once,
    // including a two-texel apron: the out-of-range centres sample the previous level's border,
    // not the first/last reduced pixel. This also handles odd sizes and one-pixel axes.
    private static unsafe void Downsample(SKBitmap atlas, SKRect previous, SKRect target)
    {
        int w = (int)target.Width, h = (int)target.Height;
        int sw = (int)previous.Width, sh = (int)previous.Height;
        using var src = new SKBitmap();
        var pixels = (byte*)atlas.GetPixels();
        var stride = atlas.RowBytes;
        var start = pixels + (int)previous.Top * stride + (int)previous.Left * 4;
        if (!src.InstallPixels(atlas.Info.WithSize(sw, sh), (IntPtr)start, stride))
            throw new InvalidOperationException("Cannot map glass mip source");
        src.SetImmutable(); // This view only borrows the completed level; the next one is disjoint.
        using var centres = new SKBitmap(atlas.Info.WithSize(w + 4, h + 4));
        using (var canvas = new SKCanvas(centres))
        using (var shader = src.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                   new SKSamplingOptions(SKFilterMode.Linear)))
        using (var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src })
        {
            canvas.Translate(2, 2);
            canvas.Scale((float)w / sw, (float)h / sh);
            canvas.DrawPaint(paint);
        }
        var pitch = centres.RowBytes;
        var srcPixels = (byte*)centres.GetPixels() + 2 * pitch + 8;
        var dst = pixels + (int)target.Top * stride + (int)target.Left * 4;
        // Independent bands only for large captures. Keep spare cores for the compositor,
        // don't partition the tiny levels and join before either pixel owner can be released.
        int bands = Math.Min(Math.Min(Environment.ProcessorCount / 2, 4), w * h / 262144);
        if (bands < 2) FilterRows(srcPixels, dst, pitch, stride, w, 0, h);
        else Parallel.For(0, bands, band =>
            FilterRows(srcPixels, dst, pitch, stride, w, h * band / bands, h * (band + 1) / bands));
        atlas.NotifyPixelsChanged();
        GC.KeepAlive(centres);
    }

    // All four weights are exact multiples of 1/16384. Widen before accumulating four
    // neighbours and round once, keeping a constant colour constant through every level.
    private const int One = 1 << 14;
    private const int Centre = (int)(LiquidGlassSettings.MipCenterWeight * One);
    private const int Inner = (int)(LiquidGlassSettings.MipInnerWeight * One);
    private const int Diagonal = (int)(LiquidGlassSettings.MipDiagonalWeight * One);
    private const int Outer = (int)(LiquidGlassSettings.MipOuterWeight * One);

    private static unsafe void FilterRows(byte* src, byte* dst, int pitch, int stride, int w, int start, int end)
    {
        for (int y = start; y < end; y++) FilterRow(src + y * pitch, dst + y * stride, pitch, w * 4);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static unsafe void FilterRow(byte* p, byte* dst, int dy, int n)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= n - Vector<byte>.Count; i += Vector<byte>.Count)
            {
                var c = Load(p + i);
                var a = Four(p + i, 4, dy);
                var d = Four(p + i, dy + 4, dy - 4);
                var o = Four(p + i, 8, 2 * dy);
                var lo = Mix(Vector.WidenLower(c), a.Lo, d.Lo, o.Lo);
                var hi = Mix(Vector.WidenUpper(c), a.Hi, d.Hi, o.Hi);
                Vector.Narrow(lo, hi).CopyTo(new Span<byte>(dst + i, Vector<byte>.Count));
            }
        }
        for (; i < n; i++)
        {
            var q = p + i;
            var a = q[-4] + q[4] + q[-dy] + q[dy];
            var d = q[-dy-4] + q[-dy+4] + q[dy-4] + q[dy+4];
            var o = q[-8] + q[8] + q[-2*dy] + q[2*dy];
            dst[i] = (byte)((Centre * *q + Inner * a + Diagonal * d + Outer * o + One / 2) >> 14);
        }

        static Vector<byte> Load(byte* q) => new(new ReadOnlySpan<byte>(q, Vector<byte>.Count));
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static (Vector<ushort> Lo, Vector<ushort> Hi) Four(byte* q, int x, int y)
        {
            var a = Load(q - x); var b = Load(q + x); var c = Load(q - y); var d = Load(q + y);
            return (Vector.WidenLower(a) + Vector.WidenLower(b) + Vector.WidenLower(c) + Vector.WidenLower(d),
                    Vector.WidenUpper(a) + Vector.WidenUpper(b) + Vector.WidenUpper(c) + Vector.WidenUpper(d));
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<ushort> Mix(Vector<ushort> c, Vector<ushort> a, Vector<ushort> d, Vector<ushort> o)
        {
            var lo = Vector.WidenLower(c) * Centre + Vector.WidenLower(a) * Inner +
                     Vector.WidenLower(d) * Diagonal + Vector.WidenLower(o) * Outer;
            var hi = Vector.WidenUpper(c) * Centre + Vector.WidenUpper(a) * Inner +
                     Vector.WidenUpper(d) * Diagonal + Vector.WidenUpper(o) * Outer;
            var round = new Vector<uint>(One / 2);
            return Vector.Narrow((lo + round) >> 14, (hi + round) >> 14);
        }
    }

    /// <summary>
    /// CPU trilinear sample in normalized base texel space. Used by the CPU twin and the checks;
    /// mirrors the SkSL <c>sampleAtlas</c> exactly.
    /// </summary>
    public static bool TrySample(SKBitmap atlas, SKRect[]? rects, SKSize baseSize, int lastLevel,
        float baseX, float baseY, float lod, out float r, out float g, out float b)
    {
        if (atlas == null || atlas.GetPixels() == IntPtr.Zero || baseSize.Width <= 0 || baseSize.Height <= 0)
        {
            r = g = b = 0f;
            return false;
        }

        var rectArray = rects ?? new[] { new SKRect(0, 0, atlas.Width, atlas.Height) };
        var last = rects == null ? 0 : Math.Clamp(lastLevel, 0, rectArray.Length - 1);
        var bounded = Math.Clamp(lod, 0f, last);
        var lower = (int)MathF.Floor(bounded);
        var weight = bounded - lower;
        lower = Math.Clamp(lower, 0, last);

        SampleLevel(atlas, rectArray[lower], baseSize, baseX, baseY, out r, out g, out b);
        if (weight <= 0.0001f || lower + 1 > last) return true;

        SampleLevel(atlas, rectArray[lower + 1], baseSize, baseX, baseY, out var r2, out var g2, out var b2);
        r += (r2 - r) * weight;
        g += (g2 - g) * weight;
        b += (b2 - b) * weight;
        return true;
    }

    /// <summary>CPU bilinear fetch of one atlas level at normalized base texel coordinates.</summary>
    public static void SampleLevel(SKBitmap atlas, SKRect rect, SKSize baseSize, float baseX, float baseY,
        out float r, out float g, out float b)
    {
        var w = Math.Max(1f, rect.Width);
        var h = Math.Max(1f, rect.Height);
        var lx = Math.Clamp(baseX * (w / baseSize.Width), 0.5f, Math.Max(0.5f, w - 0.5f));
        var ly = Math.Clamp(baseY * (h / baseSize.Height), 0.5f, Math.Max(0.5f, h - 0.5f));

        var cx = rect.Left + lx - 0.5f;
        var cy = rect.Top + ly - 0.5f;
        var x0 = (int)MathF.Floor(cx);
        var y0 = (int)MathF.Floor(cy);
        var fx = cx - x0;
        var fy = cy - y0;
        var minX = (int)MathF.Round(rect.Left);
        var minY = (int)MathF.Round(rect.Top);
        var maxX = Math.Max(minX, (int)MathF.Ceiling(rect.Right) - 1);
        var maxY = Math.Max(minY, (int)MathF.Ceiling(rect.Bottom) - 1);
        x0 = Math.Clamp(x0, minX, maxX);
        y0 = Math.Clamp(y0, minY, maxY);
        var x1 = Math.Min(x0 + 1, maxX);
        var y1 = Math.Min(y0 + 1, maxY);

        ReadRgb(atlas, x0, y0, out var r00, out var g00, out var b00);
        ReadRgb(atlas, x1, y0, out var r10, out var g10, out var b10);
        ReadRgb(atlas, x0, y1, out var r01, out var g01, out var b01);
        ReadRgb(atlas, x1, y1, out var r11, out var g11, out var b11);

        r = Lerp(Lerp(r00, r10, fx), Lerp(r01, r11, fx), fy);
        g = Lerp(Lerp(g00, g10, fx), Lerp(g01, g11, fx), fy);
        b = Lerp(Lerp(b00, b10, fx), Lerp(b01, b11, fx), fy);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static unsafe void ReadRgb(SKBitmap bitmap, int x, int y, out float r, out float g, out float b)
    {
        var ptr = (byte*)bitmap.GetPixels();
        var p = ptr + y * bitmap.RowBytes + x * 4;
        b = p[0] / 255f;
        g = p[1] / 255f;
        r = p[2] / 255f;
    }
}
