using System;
using SkiaSharp;

namespace DeskCanvas.Services.LiquidGlass;

/// <summary>
/// The packed mip atlas the HyperAppleGlass optical model samples. It mirrors the native
/// <c>13-tap packed mip atlas</c>: level 0 is the sharp backdrop, and each following level is a
/// half-resolution box/bilinear reduction packed in a compact strip beside it (below for a wide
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

        var rects = new SKRect[LiquidGlassCore.AtlasLevels];
        for (var i = 0; i < rects.Length; i++)
            rects[i] = new SKRect(0, 0, 1, 1);
        rects[0] = new SKRect(0, 0, bw, bh);

        var levels = new System.Collections.Generic.List<SKBitmap> { baseBitmap };
        var owned = new System.Collections.Generic.List<SKBitmap>();
        var lastLevel = 0;
        try
        {
            var prev = baseBitmap;
            for (var level = 1; level < rects.Length; level++)
            {
                var outW = Math.Max(1, prev.Width / 2);
                var outH = Math.Max(1, prev.Height / 2);
                if (prev.Width <= 1 && prev.Height <= 1) break;

                var next = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Opaque));
                if (next.GetPixels() == IntPtr.Zero)
                {
                    next.Dispose();
                    break;
                }

                owned.Add(next);
                using (var canvas = new SKCanvas(next))
                using (var source = SKImage.FromBitmap(prev))
                using (var paint = new SKPaint { IsAntialias = false })
                {
                    canvas.Clear(SKColors.Black);
                    canvas.DrawImage(source, new SKRect(0, 0, outW, outH),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
                    canvas.Flush();
                }

                var left = row ? bw - (bw >> (level - 1)) : bw;
                var top = row ? bh : bh - (bh >> (level - 1));
                rects[level] = new SKRect(left, top, left + outW, top + outH);
                if (left + outW > atlasW || top + outH > atlasH)
                {
                    atlasW = Math.Max(atlasW, left + outW);
                    atlasH = Math.Max(atlasH, top + outH);
                }

                levels.Add(next);
                prev = next;
                lastLevel = level;
            }

            var atlas = new SKBitmap(new SKImageInfo(atlasW, atlasH, SKColorType.Bgra8888, SKAlphaType.Opaque));
            if (atlas.GetPixels() == IntPtr.Zero)
            {
                atlas.Dispose();
                return (null!, default);
            }

            using (var canvas = new SKCanvas(atlas))
            using (var paint = new SKPaint { IsAntialias = false })
            {
                canvas.Clear(SKColors.Black);
                for (var level = 0; level < levels.Count; level++)
                {
                    var rect = rects[level];
                    using var image = SKImage.FromBitmap(levels[level]);
                    canvas.DrawImage(image, new SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
                        new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), paint);
                }
                canvas.Flush();
            }

            atlas.SetImmutable();
            return (atlas, new Layout(rects, new SKSize(bw, bh), lastLevel));
        }
        finally
        {
            foreach (var bitmap in owned) bitmap.Dispose();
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

/// <summary>Shared optical constants referenced by the atlas builder.</summary>
internal static class LiquidGlassCore
{
    public static int AtlasLevels => DeskCanvas.Core.Models.Settings.LiquidGlassSettings.AtlasLevels;
}
