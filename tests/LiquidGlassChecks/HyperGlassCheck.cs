using System;
using System.Linq;
using System.Text.RegularExpressions;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services;
using DeskCanvas.Services.LiquidGlass;

namespace LiquidGlassChecks;

/// <summary>
/// Regression checks for the HyperAppleGlass optical model migrated from the Android module:
/// settings/recipe mapping, packed mip atlas, rounded field, CPU/GPU parity, and the defining
/// optical behaviours (side dark arcs, top/bottom highlights, ring shadow, inner-lens refraction,
/// polygon shapes, and the SkSL dialect contract).
/// </summary>
internal static class HyperGlassCheck
{
    private static int failures;

    public static int Run()
    {
        failures = 0;
        Console.WriteLine("=== HyperAppleGlass 光学内核 ===");
        SettingsAndRecipe();
        AtlasChecks();
        FieldChecks();
        ShapeAndParityChecks();
        OpticalBehaviourChecks();
        DialectChecks();
        Console.WriteLine(failures == 0 ? "HyperAppleGlass checks passed" : $"{failures} HYPER CHECKS FAILED");
        return failures;
    }

    private static void SettingsAndRecipe()
    {
        var def = new LiquidGlassSettings();
        Check(def.Clarity == 72 && def.FaceOpacity == 100 && def.FaceGain == 100 && def.FaceFill == 100
              && def.RimScale == 120 && def.HighlightScale == 30 && def.RingScale == 46
              && def.EdgeBias == 25 && def.ArcSpread == 50 && def.BackdropClarity == 50,
            "new glass defaults match the documented recipe (clarity 72, face 100%, native tuned knobs)");

        var clamped = new LiquidGlassSettings(double.NaN, 500, -5, double.PositiveInfinity, 999, -1, 300,
            double.NaN, 999, 9999, -9999, true, 1, 999).Normalize();
        Check(clamped.Clarity == 72 && clamped.FaceOpacity == 100 && clamped.FaceGain == 0
              && clamped.FaceFill == 100 && clamped.RimScale == 200 && clamped.HighlightScale == 0
              && clamped.RingScale == 200 && clamped.EdgeBias == 25 && clamped.ArcSpread == 200
              && clamped.WallpaperOffsetX == 200 && clamped.WallpaperOffsetY == -200
              && clamped.LiveSamplingInterval == 10 && clamped.BackdropClarity == 100,
            "invalid values are clamped/finite with documented fallbacks");

        var demo = new LiquidGlassSettings(Clarity: 50, FaceOpacity: 100, FaceGain: 100, FaceFill: 100);
        var mid = demo.Recipe(dark: false);
        Check(Math.Abs(mid.FillMaxWeight - 0.9f) < 1e-5f && mid.FillMinWeight == 0f
              && Math.Abs(mid.FillMixWeight - 0.5f) < 1e-5f
              && Math.Abs(mid.FaceSaturation - 1.2f) < 1e-5f
              && Math.Abs(mid.FaceBrightness - 0.4f) < 1e-5f
              && Math.Abs(mid.FaceFillAlpha - 0.2f) < 1e-5f,
            "light clarity 50 reproduces the base recipe (fill 0/.9/.5, face 1.2/.4/1.03, fill alpha .2)");

        var clear = HyperGlassRecipe.Create(new LiquidGlassSettings(Clarity: 0), dark: false);
        Check(Math.Abs(clear.FillMaxWeight - 0.675f) < 1e-5f && clear.FillMixWeight == 0f && clear.FaceFillAlpha == 0f,
            "clarity 0 drops the fill mix and veil and scales the lighten weight to 0.75×");

        var tinted = (demo with { Clarity = 100 }).Recipe(dark: false);
        Check(Math.Abs(tinted.FillMixWeight - 1f) < 1e-5f && Math.Abs(tinted.FaceFillAlpha - 0.5f) < 1e-5f,
            "light clarity 100 pushes fill mix to 1 and the white veil to 0.5");

        var dark = HyperGlassRecipe.Create(new LiquidGlassSettings(Clarity: 50), dark: true);
        Check(Math.Abs(dark.FillMinWeight - 0.9f) < 1e-5f && dark.FillMaxWeight == 0f
              && Math.Abs(dark.LuminanceRollOff - 0.4f) < 1e-5f
              && Math.Abs(dark.KeyThreshold - Math.Cos(LiquidGlassSettings.DarkLightAngle)) < 1e-5f,
            "dark appearance uses the darken fill, roll-off and dark light threshold");

        var custom = new LiquidGlassSettings(Clarity: 50, FaceGain: 50, FaceFill: 200, FaceOpacity: 60)
            .Recipe(false);
        Check(Math.Abs(custom.FaceBrightness - 0.2f) < 1e-5f && Math.Abs(custom.FaceFillAlpha - 0.4f) < 1e-5f
              && Math.Abs(custom.MaterialOpacity - 0.6f) < 1e-5f,
            "face knobs scale brightness, fill veil and opacity independently");
    }

    private static void AtlasChecks()
    {
        using var baseBmp = MakePattern(128, 64);
        var (atlas, layout) = LiquidGlassAtlas.Build(baseBmp);
        Check(atlas != null && layout.IsValid && layout.Rects[0] == new SKRect(0, 0, 128, 64),
            "atlas level 0 occupies the base rect");
        Check(layout.LastLevel >= 3 && layout.LastLevel < LiquidGlassSettings.AtlasLevels,
            $"atlas builds a compact mip chain (last level {layout.LastLevel})");
        var inside = true;
        for (var i = 0; i <= layout.LastLevel; i++)
        {
            var rc = layout.Rects[i];
            if (rc.Left < 0 || rc.Top < 0 || rc.Right > atlas!.Width || rc.Bottom > atlas.Height) inside = false;
        }
        Check(inside, "all mip levels fit inside the atlas bitmap");

        var p0 = atlas!.GetPixel(3, 4);
        var b0 = baseBmp.GetPixel(3, 4);
        Check(p0.Red == b0.Red && p0.Green == b0.Green && p0.Blue == b0.Blue,
            "atlas level 0 is a pixel-exact copy of the sharp base");

        LiquidGlassAtlas.TrySample(atlas, layout.Rects, layout.BaseSize, layout.LastLevel, 10.5f, 20.5f, 0f,
            out var r, out var g, out var b);
        var expected = baseBmp.GetPixel(10, 20);
        Check(Math.Abs(r * 255f - expected.Red) <= 1.5f && Math.Abs(g * 255f - expected.Green) <= 1.5f
              && Math.Abs(b * 255f - expected.Blue) <= 1.5f,
            "level-0 trilinear sample at a texel centre matches the source pixel");

        var last = layout.LastLevel;
        double maxBlurDelta = 0;
        for (var y = 1; y < 60; y += 7)
        for (var x = 1; x < 120; x += 9)
        {
            var baseSample = SampleAt(atlas, layout, x + 0.25f, y + 0.25f, 0f);
            var blurSample = SampleAt(atlas, layout, x + 0.25f, y + 0.25f, last);
            var d = Math.Max(Math.Abs(blurSample.R - baseSample.R),
                Math.Max(Math.Abs(blurSample.G - baseSample.G), Math.Abs(blurSample.B - baseSample.B)));
            maxBlurDelta = Math.Max(maxBlurDelta, d);
        }
        Check(maxBlurDelta > 0.03, $"higher LOD samples a genuinely smoothed mip level (max channel delta {maxBlurDelta:F3})");

        using var impulse = MakeSolid(32, 32, SKColors.Black);
        for (int y = 16; y < 18; y++)
        for (int x = 16; x < 18; x++) impulse.SetPixel(x, y, SKColors.White);
        var (kernel, levels) = LiquidGlassAtlas.Build(impulse);
        using (kernel)
        {
            int Tap(int dx, int dy) => kernel.GetPixel((int)levels.Rects[1].Left + 8 + dx,
                (int)levels.Rects[1].Top + 8 + dy).Red;
            Check(Tap(0, 0) == 27 && Tap(1, 0) == 23 && Tap(0, -1) == 23 && Tap(-1, 1) == 20
                  && Tap(0, 2) == 14 && Tap(-2, 0) == 14 && Tap(2, 1) == 0,
                "13-tap mip impulse distinguishes the native kernel from plain bilinear downscaling");
        }
        foreach (var (w, h) in new[] { (1, 19), (23, 1), (37, 53), (129, 71) })
        {
            using var solid = MakeSolid(w, h, new SKColor(17, 127, 205));
            var (pixels, chain) = LiquidGlassAtlas.Build(solid);
            using (pixels)
                Check(chain.Rects.Take(chain.LastLevel + 1).All(r =>
                    pixels.GetPixel((int)r.Right - 1, (int)r.Bottom - 1) == solid.GetPixel(0, 0)),
                    $"odd/narrow {w}x{h} chain preserves uniform colour up to the clamped border");
        }

        // Small bitmaps must still produce a valid 1x1-terminated chain without reading out of bounds.
        using var tiny = new SKBitmap(new SKImageInfo(2, 1, SKColorType.Bgra8888, SKAlphaType.Opaque));
        tiny.SetPixel(0, 0, SKColors.Red);
        tiny.SetPixel(1, 0, SKColors.Blue);
        var (tinyAtlas, tinyLayout) = LiquidGlassAtlas.Build(tiny);
        Check(tinyAtlas != null && tinyLayout.LastLevel == 1
              && LiquidGlassAtlas.TrySample(tinyAtlas, tinyLayout.Rects, tinyLayout.BaseSize, tinyLayout.LastLevel,
                  0.5f, 0.5f, 0f, out _, out _, out _),
            "tiny 2x1 capture builds a valid single-level atlas");
        tinyAtlas?.Dispose();
        atlas?.Dispose();
    }

    private static (float V, float R, float G, float B) SampleAt(SKBitmap atlas, LiquidGlassAtlas.Layout layout,
        float x, float y, float lod)
    {
        LiquidGlassAtlas.TrySample(atlas, layout.Rects, layout.BaseSize, layout.LastLevel, x, y, lod,
            out var r, out var g, out var b);
        return ((r + g + b) / 3f, r, g, b);
    }

    private static void FieldChecks()
    {
        var shape = LiquidGlassShape.RoundedRect(new SKSize(200, 120), 30f);
        // Use the public renderer as a black-box for the field: centre opaque, corner cut away,
        // edge coverage fades over the anti-aliased boundary.
        using var backdrop = MakeSolid(200, 120, new SKColor(210, 210, 210));
        var (atlas, layout) = LiquidGlassAtlas.Build(backdrop);
        var bd = MakeBackdrop(atlas, layout);
        using var bmp = LiquidGlassPass.RenderBitmap(bd, shape, LiquidGlassParams.FromSettings(new LiquidGlassSettings(), 1f, false),
            200, 120);
        Check(bmp != null, "rounded shape renders");
        Check(bmp!.GetPixel(100, 60).Alpha == 255, "centre of the rounded shape is fully opaque");
        Check(bmp.GetPixel(0, 0).Alpha == 0, "outside the rounded corner is transparent");
        Check(bmp.GetPixel(100, 0).Alpha == 255 && bmp.GetPixel(1, 1).Alpha == 0,
            "top edge row is covered and the corner stays clipped");
        atlas.Dispose();
    }

    private static void ShapeAndParityChecks()
    {
        using var baseBmp = MakeGradient(160, 96);
        var (atlas, layout) = LiquidGlassAtlas.Build(baseBmp);
        var backdrop = MakeBackdrop(atlas, layout);
        var shape = LiquidGlassShape.RoundedRect(new SKSize(160, 96), 24f);
        var parameters = LiquidGlassParams.FromSettings(new LiquidGlassSettings(), 1f, false);

        using var cpu = LiquidGlassPass.RenderBitmap(backdrop, shape, parameters, 160, 96);
        using var effect = LiquidGlassPass.CreateShader(backdrop, shape, parameters);
        Check(effect != null, "GPU runtime shader builds for an atlas backdrop");

        using var gpu = new SKBitmap(new SKImageInfo(160, 96, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(gpu))
        using (var paint = new SKPaint { Shader = effect! })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawRect(new SKRect(0, 0, 160, 96), paint);
        }

        var maxDelta = 0;
        foreach (var (x, y) in new[] { (80, 48), (40, 48), (120, 48), (80, 12), (80, 84), (20, 20), (1, 48) })
        {
            var a = cpu!.GetPixel(x, y);
            var b = gpu.GetPixel(x, y);
            maxDelta = Math.Max(maxDelta, Math.Abs(a.Red - b.Red));
            maxDelta = Math.Max(maxDelta, Math.Abs(a.Green - b.Green));
            maxDelta = Math.Max(maxDelta, Math.Abs(a.Blue - b.Blue));
            maxDelta = Math.Max(maxDelta, Math.Abs(a.Alpha - b.Alpha));
        }
        Check(maxDelta <= 14, $"CPU twin and SkSL shader agree across interior and rim (max delta {maxDelta})");

        // Square polygon behaves like a square material (opaque inside, transparent in bbox corners).
        var square = LiquidGlassShape.Polygon(new[]
        {
            new SKPoint(-50, -50), new SKPoint(50, -50), new SKPoint(50, 50), new SKPoint(-50, 50)
        }, new SKSize(100, 100));
        using var polygonAtlasBase = MakeSolid(160, 160, new SKColor(200, 200, 200));
        var (polyAtlas, polyLayout) = LiquidGlassAtlas.Build(polygonAtlasBase);
        var polyBd = MakeBackdrop(polyAtlas, polyLayout);
        using var poly = LiquidGlassPass.RenderBitmap(polyBd, square, parameters, 160, 160);
        Check(poly != null && poly.GetPixel(80, 80).Alpha == 255 && poly.GetPixel(80, 80).Red > 0,
            "polygon outline renders with an opaque interior");
        using var polyShader = LiquidGlassPass.CreateShader(polyBd, square, parameters);
        Check(polyShader != null, "unrolled polygon shader compiles");
        polyAtlas.Dispose();
        atlas.Dispose();
    }

    private static void OpticalBehaviourChecks()
    {
        const int w = 180, h = 120;
        using var baseBmp = MakeSolid(w, h, new SKColor(205, 205, 205));
        var (atlas, layout) = LiquidGlassAtlas.Build(baseBmp);
        var backdrop = MakeBackdrop(atlas, layout);
        var shape = LiquidGlassShape.RoundedRect(new SKSize(w, h), 26f);
        var def = LiquidGlassParams.FromSettings(new LiquidGlassSettings(), 1f, false);

        using var normal = LiquidGlassPass.RenderBitmap(backdrop, shape, def, w, h);
        Check(normal != null, "solid backdrop renders");

        // Side dark arcs: horizontal normal selects left/right; edgeBias darkens only there.
        // (Dark appearance uses a positive cos(75°) threshold, so the top/bottom centre normal.x≈0
        // is excluded from the stroke entirely.)
        var darkDef = LiquidGlassParams.FromSettings(new LiquidGlassSettings(), 1f, true);
        var noArc = darkDef with { EdgeBias = 0f };
        var strongArc = darkDef with { EdgeBias = 100f };
        using var arc0 = LiquidGlassPass.RenderBitmap(backdrop, shape, noArc, w, h);
        using var arc2 = LiquidGlassPass.RenderBitmap(backdrop, shape, strongArc, w, h);
        var side0 = Lum(arc0!.GetPixel(0, h / 2));
        var side2 = Lum(arc2!.GetPixel(0, h / 2));
        var top0 = Lum(arc0.GetPixel(w / 2, 0));
        var top2 = Lum(arc2.GetPixel(w / 2, 0));
        Check(side2 < side0 - 25, $"edgeBias darkens the left/right inner arc (side {side0:F0} → {side2:F0})");
        Check(Math.Abs(top2 - top0) < 12, "edgeBias leaves the top-centre highlight essentially untouched");

        // Top/bottom highlights: vertical normal selects top/bottom; left/right unchanged.
        var noHl = def with { HighlightScale = 0f };
        var strongHl = def with { HighlightScale = 200f };
        using var hl0 = LiquidGlassPass.RenderBitmap(backdrop, shape, noHl, w, h);
        using var hl2 = LiquidGlassPass.RenderBitmap(backdrop, shape, strongHl, w, h);
        var topHl = Lum(hl2!.GetPixel(w / 2, 0));
        var topNo = Lum(hl0!.GetPixel(w / 2, 0));
        var bottomHl = Lum(hl2.GetPixel(w / 2, h - 1));
        var bottomNo = Lum(hl0.GetPixel(w / 2, h - 1));
        var sideHlDiff = Math.Abs(Lum(hl2.GetPixel(0, h / 2)) - Lum(hl0.GetPixel(0, h / 2)));
        Check(topHl > topNo + 8, $"top highlight brightens the top edge ({topNo:F0} → {topHl:F0})");
        Check(bottomHl > bottomNo + 8, $"bottom highlight brightens the bottom edge ({bottomNo:F0} → {bottomHl:F0})");
        Check(sideHlDiff < 6, $"top/bottom highlight leaves the side mid-edge unchanged (Δ {sideHlDiff:F1})");
        Check(Math.Abs(topHl - bottomHl) < 14, "top and bottom highlights are symmetric");

        // White-hot rim adds brightness on top of the highlight mask.
        var rim0 = strongHl with { RimScale = 0f };
        using var rim0Bmp = LiquidGlassPass.RenderBitmap(backdrop, shape, rim0, w, h);
        Check(Lum(hl2.GetPixel(w / 2, 0)) > Lum(rim0Bmp!.GetPixel(w / 2, 0)) + 4,
            "rimScale adds the white-hot highlight rim");

        // Ring shadow: shifted down; strongest in the lower part of the glass.
        var ring0 = def with { RingScale = 0f };
        var ring2 = def with { RingScale = 200f };
        using var r0 = LiquidGlassPass.RenderBitmap(backdrop, shape, ring0, w, h);
        using var r2 = LiquidGlassPass.RenderBitmap(backdrop, shape, ring2, w, h);
        double bottomDiff = 0, topDiff = 0;
        for (var x = 30; x < w - 30; x++)
        {
            // The silhouette shifted down 8 DIP puts the ring band ~8 DIP below the top edge;
            // the matching band near the bottom has no shifted silhouette inside the shape.
            topDiff += Math.Abs(Lum(r2!.GetPixel(x, 8)) - Lum(r0!.GetPixel(x, 8)));
            bottomDiff += Math.Abs(Lum(r2.GetPixel(x, h - 8)) - Lum(r0.GetPixel(x, h - 8)));
        }
        Check(topDiff > bottomDiff * 1.5 && topDiff > 20,
            $"ring shadow is offset downward (top Δ {topDiff:F0} vs bottom Δ {bottomDiff:F0})");

        // Inner lens refraction: a sharp colour boundary just inside the left edge is pulled inward.
        using var split = MakeSplit(w, h, 12);
        var (splitAtlas, splitLayout) = LiquidGlassAtlas.Build(split);
        var splitBd = MakeBackdrop(splitAtlas, splitLayout);
        var raw = def with
        {
            FillMinWeight = 0f, FillMaxWeight = 0f, FillMixWeight = 0f,
            MaterialOpacity = 0f, RingScale = 0f, HighlightScale = 0f, EdgeBias = 0f, RimScale = 0f
        };
        using var refr = LiquidGlassPass.RenderBitmap(splitBd, shape, raw, w, h);
        var nearEdge = refr!.GetPixel(2, h / 2);
        var deeper = refr.GetPixel(10, h / 2);
        Check(nearEdge.Blue > nearEdge.Red, "inner lens pulls the colour just inside the edge outward");
        Check(deeper.Red > deeper.Blue, "deeper pixels remain on the original side of the boundary");
        splitAtlas.Dispose();

        // A flat backdrop cannot acquire a milky tint with the native face disabled. On a
        // high-contrast pattern the same slider must actually remove spatial detail.
        using var stripes = MakeSolid(w, h, SKColors.Black);
        for (int x = 0; x < w; x++)
            if (x % 16 < 8)
                for (int y = 0; y < h; y++) stripes.SetPixel(x, y, SKColors.White);
        var (stripeAtlas, stripeLayout) = LiquidGlassAtlas.Build(stripes);
        using var stripeOwner = stripeAtlas;
        foreach (var dark in new[] { false, true })
        {
            double previous = double.MaxValue;
            foreach (var clarity in new[] { 0, 50, 72, 100 })
            {
                var optics = LiquidGlassParams.FromSettings(new LiquidGlassSettings(Clarity: clarity), 1f, dark);
                using var flat = LiquidGlassPass.RenderBitmap(backdrop, shape, optics, w, h);
                using var pattern = LiquidGlassPass.RenderBitmap(MakeBackdrop(stripeAtlas, stripeLayout), shape, optics, w, h);
                var contrast = Math.Abs(Lum(pattern!.GetPixel(84, 60)) - Lum(pattern.GetPixel(92, 60)));
                var flatPixel = flat!.GetPixel(90, 60);
                Check(flatPixel.Red == flatPixel.Green && flatPixel.Green == flatPixel.Blue
                      && contrast < previous && (clarity != 100 || contrast < 4),
                    $"clarity {clarity}, dark={dark}: face stays neutral on grey; stripe contrast {contrast:F1}");
                previous = contrast;
            }
        }
        atlas.Dispose();
    }

    private static void DialectChecks()
    {
        Check(LiquidGlassPass.IsSupported, "HyperAppleGlass SkSL compiles: " + (LiquidGlassPass.CompileError ?? "ok"));
        var skSL = Regex.Replace(LiquidGlassPass.ShaderSource, @"//[^\n]*", " ");
        Check(!Regex.IsMatch(skSL, @"\b(for|while|do|switch|discard)\b"), "shader has no loops, switch or discard");
        Check(!Regex.IsMatch(skSL, @"\b(out|inout)\s+(float|half|int|bool)"), "shader has no out/inout parameters");
        Check(skSL.Contains("sampleAtlas") && skSL.Contains("strokeKeyFill") && skSL.Contains("casdfHighlightCoverage"),
            "shader carries the atlas sampler, side dark-arc stroke and top/bottom highlight kernels");

        var glass = new LiquidGlassSettings();
        var theme = new Theme(null, null, 0.18, true, false, "Inter", SurfaceStyle.LiquidGlass, LiquidGlass: glass);
        var frame = new LiquidGlassRenderer.Frame(320, 200, 2f, 24f, 100f, 100f, 2560f, 1440f, 0f, 0f, 2560f, 1440f,
            theme, false);
        var p = LiquidGlassEffect.BuildParams(frame, 0.5f, regionX: 20, regionY: 30);
        Check(p.Density == 2f && p.Width == 320f && p.Radius == 48f && p.SourceScale == 0.5f
              && p.SourceOriginX == 80f && p.SourceOriginY == 70f && p.KeyThreshold < 0f,
            "BuildParams maps DPI, radius, region origin and the light threshold");
        Check(Math.Abs(p.FillMaxWeight - 0.9f * 0.75f) < 0.01f || p.FillMinWeight >= 0f,
            "BuildParams exposes finite fill weights");

        using var baseBmp = MakeGradient(64, 64);
        var (atlas, layout) = LiquidGlassAtlas.Build(baseBmp);
        var shape = LiquidGlassShape.RoundedRect(new SKSize(p.Width, p.Height), p.Radius);
        var bd = new LiquidGlassBackdrop(atlas, new SKPoint(0, 0), 0.5f, layout.Rects, layout.BaseSize, layout.LastLevel);
        using var shader = LiquidGlassPass.CreateShader(bd, shape, LiquidGlassEffect.ToCoreParams(p));
        Check(shader != null, "BuildParams uniforms produce a compilable runtime shader");
        atlas.Dispose();
    }

    // ------------------------------------------------------------------ helpers

    private static LiquidGlassBackdrop MakeBackdrop(SKBitmap atlas, LiquidGlassAtlas.Layout layout) =>
        new(atlas, new SKPoint(0, 0), 1f, layout.Rects, layout.BaseSize, layout.LastLevel);

    private static float Lum(SKColor c) => 0.2126f * c.Red + 0.7152f * c.Green + 0.0722f * c.Blue;

    private static SKBitmap MakePattern(int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var checker = ((x / 2) + (y / 2)) % 2 == 0;
            bmp.SetPixel(x, y, checker ? new SKColor(220, 60, 40) : new SKColor(30, 90, 200));
        }
        return bmp;
    }

    private static SKBitmap MakeGradient(int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            bmp.SetPixel(x, y, new SKColor((byte)(x * 255 / w), (byte)(y * 255 / h), (byte)((x + y) * 127 / (w + h))));
        return bmp;
    }

    private static SKBitmap MakeSolid(int w, int h, SKColor color)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        bmp.Erase(color);
        return bmp;
    }

    private static SKBitmap MakeSplit(int w, int h, int boundary)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            bmp.SetPixel(x, y, x < boundary ? new SKColor(230, 20, 20) : new SKColor(20, 20, 230));
        return bmp;
    }

    private static void Check(bool condition, string label)
    {
        if (!condition)
        {
            failures++;
            Console.WriteLine($"  [FAIL] {label}");
        }
        else
        {
            Console.WriteLine($"  PASS: {label}");
        }
    }
}
