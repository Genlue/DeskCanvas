using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services.LiquidGlass;

/// <summary>
/// The HyperAppleGlass liquid-glass material as a reusable pass: backdrop atlas + closed shape +
/// resolved optics → glass. It knows nothing about widgets, windows, wallpapers or Avalonia.
/// <para>
/// The optical model is a direct port of the HyperAppleGlass / Glasmio kernels: rounded-rect SDF
/// and normal, dual Snell-style lenses (12.5 DIP inner / 25 DIP displacement and a 16 DIP outer
/// lens confined to the last DIP), a distance-scaled mip atlas blur, an 8 DIP two-tap fill layer
/// mixed by min/max/mix weights, a face grade, a down-shifted ring shadow, side dark arcs selected
/// by the horizontal normal, and top/bottom highlights selected by the vertical normal followed by
/// a vibrant matrix and a white-hot rim.
/// </para>
/// <para>
/// The SkSL stays inside the dialect contract: no loops, no switch, no out/inout parameters and no
/// discard. Fixed-count native loops (the two shape fields and the four atlas rays) are written out
/// explicitly; the mip level lookup is an if-chain over the packed level uniforms.
/// </para>
/// </summary>
public static class LiquidGlassPass
{
    private static readonly object Gate = new();
    private static readonly Dictionary<ShapeKey, SKRuntimeEffect?> Effects = new();

    private readonly record struct ShapeKey(bool Polygon, int Edges);

    private static string? baseSource;

    /// <summary>True when the runtime shader compiles on this build. Check before selecting the GPU path.</summary>
    public static bool IsSupported
    {
        get
        {
            var effect = EnsureEffect(new ShapeKey(false, 0));
            return effect != null;
        }
    }

    /// <summary>The compilation error for the base (rounded rectangle) source, when unsupported.</summary>
    public static string? CompileError { get; private set; }

    /// <summary>The base SkSL, for diagnostics and source-level guards. Polygon variants are generated on demand.</summary>
    public static string ShaderSource => baseSource ??= Expand(BuildSource(0));

    // ------------------------------------------------------------------ public API

    /// <summary>Build a shader for one surface. <paramref name="backdrop"/> is borrowed, never disposed.</summary>
    public static SKShader? CreateShader(LiquidGlassBackdrop backdrop, LiquidGlassShape shape,
        LiquidGlassParams parameters, SKPoint destinationOrigin = default, float destinationToLocal = 1f)
    {
        if (shape == null) return null;

        var key = shape.IsPolygon ? new ShapeKey(true, shape.EdgeCount) : new ShapeKey(false, 0);
        var effect = EnsureEffect(key);
        if (effect == null) return null;

        var optics = parameters.Normalized();
        try
        {
            var uniforms = new SKRuntimeEffectUniforms(effect)
            {
                ["size"] = new[] { shape.Size.Width, shape.Size.Height },
                ["radius"] = shape.CornerRadius,
                ["density"] = optics.Density,
                ["destOrigin"] = new[] { destinationOrigin.X, destinationOrigin.Y },
                ["destToRender"] = destinationToLocal > 0f ? destinationToLocal : 1f,
                ["srcOrigin"] = new[] { backdrop.Origin.X, backdrop.Origin.Y },
                ["srcScale"] = backdrop.Scale,
                ["fillMinW"] = optics.FillMinWeight,
                ["fillMaxW"] = optics.FillMaxWeight,
                ["fillMixW"] = optics.FillMixWeight,
                ["faceSat"] = optics.FaceSaturation,
                ["faceBright"] = optics.FaceBrightness,
                ["faceContrast"] = optics.FaceContrast,
                ["faceFillA"] = optics.FaceFillAlpha,
                ["faceFillRgb"] = new[] { optics.FaceFillR, optics.FaceFillG, optics.FaceFillB },
                ["luminanceRollOff"] = optics.LuminanceRollOff,
                ["materialOpacity"] = optics.MaterialOpacity,
                ["keyThreshold"] = optics.KeyThreshold,
                ["rimScale"] = optics.RimScale,
                ["highlightScale"] = optics.HighlightScale,
                ["ringScale"] = optics.RingScale,
                ["edgeBias"] = optics.EdgeBias,
                ["arcSpread"] = optics.ArcSpread,
                ["topHighlightStrength"] = optics.TopHighlightStrength,
                ["topHighlightAngle"] = optics.TopHighlightAngle,
                ["edgeAlpha"] = optics.EdgeAlpha,
                ["clearFraction"] = optics.ClearFraction,
                ["refractionStrength"] = optics.RefractionStrength,
                ["lensHeight"] = optics.LensHeight,
                ["chromaticDispersion"] = optics.ChromaticDispersion,
                ["edgeBlurScale"] = optics.EdgeBlurScale
            };

            PackAtlas(backdrop, uniforms);
            if (shape.IsPolygon) uniforms["verts"] = PackRing(shape);

            var children = new SKRuntimeEffectChildren(effect);
            // Reuse the backdrop's long-lived child shader when the host supplies one: the atlas
            // texture then stays the same GPU resource across per-frame material rebuilds instead
            // of being uploaded again with every new raster image.
            SKShader? content = backdrop.ContentShader;
            var ownsContent = content == null;
            content ??= backdrop.Bitmap.ToShader(
                SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            try
            {
                children["content"] = content;
                return effect.ToShader(uniforms, children);
            }
            finally
            {
                if (ownsContent) content.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Draw one surface into <paramref name="destination"/>.</summary>
    public static bool Draw(SKCanvas canvas, SKRect destination, LiquidGlassBackdrop backdrop,
        LiquidGlassShape shape, LiquidGlassParams parameters)
    {
        if (canvas == null || shape == null) return false;
        if (destination.Width <= 0f || destination.Height <= 0f) return false;

        using var shader = CreateShader(backdrop, shape, parameters);
        if (shader == null) return false;

        var scaleX = destination.Width / shape.Size.Width;
        var scaleY = destination.Height / shape.Size.Height;

        canvas.Save();
        canvas.Translate(destination.Left, destination.Top);
        if (MathF.Abs(scaleX - 1f) > 1e-6f || MathF.Abs(scaleY - 1f) > 1e-6f)
            canvas.Scale(scaleX, scaleY);

        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawRect(new SKRect(0f, 0f, shape.Size.Width, shape.Size.Height), paint);
        canvas.Restore();
        return true;
    }

    // ------------------------------------------------------------------ CPU twin

    /// <summary>
    /// The CPU twin: the same optical model evaluated per pixel. Used when the platform has no GPU
    /// context, and as the reference the geometry and optics checks are written against.
    /// </summary>
    public static SKBitmap? RenderBitmap(LiquidGlassBackdrop backdrop, LiquidGlassShape shape,
        LiquidGlassParams parameters, int width, int height)
    {
        if (shape == null || width <= 0 || height <= 0) return null;

        var optics = parameters.Normalized();
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (bitmap.GetPixels() == IntPtr.Zero)
        {
            bitmap.Dispose();
            return null;
        }

        var pixels = new SKColor[width * height];
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 8)
        };
        var atlas = backdrop.Bitmap;
        var rects = backdrop.LevelRects;
        var baseSize = backdrop.BaseSize;
        var lastLevel = backdrop.LastLevel;
        var scale = backdrop.Scale;
        var origin = backdrop.Origin;
        var density = Math.Max(optics.Density, 0.0001f);
        var toShapeInvX = shape.Size.Width / width;
        var toShapeInvY = shape.Size.Height / height;
        var halfW = shape.Size.Width * 0.5f;
        var halfH = shape.Size.Height * 0.5f;

        Parallel.For(0, height, parallel, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var px = (x + 0.5f) * toShapeInvX;
                var py = (y + 0.5f) * toShapeInvY;
                var c = new SKPoint(px - halfW, py - halfH);

                var (sdRaw, nx, ny) = EvaluateField(shape, c);
                var coverage = ShapeCoverage(sdRaw, nx, ny, optics.EdgeAlpha);
                if (coverage <= 0.0001f)
                {
                    pixels[y * width + x] = SKColors.Transparent;
                    continue;
                }

                var baseX = (origin.X + px) * scale;
                var baseY = (origin.Y + py) * scale;

                // Ring shadow: the same shape shifted down 8 DIP, sampled as a Gaussian-tail band.
                var ring = 0f;
                if (sdRaw >= -36f * density && optics.EdgeAlpha > 0f)
                {
                    var shifted = EvaluateField(shape, new SKPoint(
                        px - halfW,
                        py - (float)LiquidGlassSettings.RingOffsetDips * density - halfH)).Sd;
                    ring = RingCoverage(shifted, density, optics.RingScale, optics.ClearFraction) * optics.EdgeAlpha;
                }

                // Side dark-arc stroke: horizontal normal selects left/right; arcSpread biases both.
                var key = 0f;
                if (sdRaw >= -0.85f * density - 1f && optics.EdgeAlpha > 0f)
                {
                    key = StrokeKeyFill(-sdRaw, nx, ny, density * 1.6f, optics.KeyThreshold,
                        optics.ArcSpread) * optics.EdgeAlpha;
                }

                // Top/bottom highlight: vertical normal selects top/bottom; 2 DIP direct + 12 DIP diffuse.
                var highlightMask = 0f;
                if (optics.TopHighlightStrength > 0f && -sdRaw < 8f * density + 1f)
                {
                    highlightMask = CasdfHighlightCoverage(sdRaw, nx, ny, density,
                        optics.TopHighlightAngle, 0.75f, optics.HighlightScale) * optics.TopHighlightStrength;
                }

                // Inner lens: 12.5 DIP height, -25 DIP peak inward displacement + distance blur + optional RGB dispersion.
                var innerDisp = Displacement(sdRaw,
                    1f / Math.Max((float)LiquidGlassSettings.InnerLensHeightDips * optics.LensHeight * density, 0.0001f),
                    -(float)LiquidGlassSettings.InnerLensAmountDips * optics.RefractionStrength * density);
                var innerDepthDp = (sdRaw + innerDisp) / density;
                var innerLod = GlassLod((float)LiquidGlassSettings.EdgeBlurDips * optics.EdgeBlurScale * density * scale *
                                        BlurOpacity(innerDepthDp));
                float r, g, b;
                if (optics.ChromaticDispersion > 0.001f && MathF.Abs(innerDisp) > 0.01f)
                {
                    var dispFactor = optics.ChromaticDispersion * 0.14f;
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel,
                        baseX + nx * innerDisp * (1f + dispFactor) * scale, baseY + ny * innerDisp * (1f + dispFactor) * scale, innerLod,
                        out r, out _, out _);
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel,
                        baseX + nx * innerDisp * scale, baseY + ny * innerDisp * scale, innerLod,
                        out _, out g, out _);
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel,
                        baseX + nx * innerDisp * (1f - dispFactor) * scale, baseY + ny * innerDisp * (1f - dispFactor) * scale, innerLod,
                        out _, out _, out b);
                }
                else
                {
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel,
                        baseX + nx * innerDisp * scale, baseY + ny * innerDisp * scale, innerLod,
                        out r, out g, out b);
                }

                // Fill layer: 8 DIP blur sampled at two diagonally-offset points, min/max/mix weights.
                var hasFill = optics.FillMinWeight > 0f || optics.FillMaxWeight > 0f || optics.FillMixWeight > 0f;
                if (hasFill)
                {
                    var fillLod = GlassLod((float)LiquidGlassSettings.FillBlurDips * density * scale);
                    var off = fillLod * 0.25f;
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel, baseX - off, baseY - off,
                        fillLod, out var fr1, out var fg1, out var fb1);
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel, baseX + off, baseY + off,
                        fillLod, out var fr2, out var fg2, out var fb2);
                    var fillR = (fr1 + fr2) * 0.5f;
                    var fillG = (fg1 + fg2) * 0.5f;
                    var fillB = (fb1 + fb2) * 0.5f;
                    var rest = 1f - optics.FillMinWeight - optics.FillMaxWeight;
                    r = optics.FillMinWeight * MathF.Min(r, fillR) + optics.FillMaxWeight * MathF.Max(r, fillR) +
                        rest * r;
                    g = optics.FillMinWeight * MathF.Min(g, fillG) + optics.FillMaxWeight * MathF.Max(g, fillG) +
                        rest * g;
                    b = optics.FillMinWeight * MathF.Min(b, fillB) + optics.FillMaxWeight * MathF.Max(b, fillB) +
                        rest * b;
                    r += (fillR - r) * optics.FillMixWeight;
                    g += (fillG - g) * optics.FillMixWeight;
                    b += (fillB - b) * optics.FillMixWeight;
                }

                // Outer lens: 16 DIP height/amount, active over the last DIP at the silhouette.
                var outerProgress = Math.Clamp((sdRaw + density) / Math.Max(density, 0.0001f), 0f, 1f);
                var outerWeight = (float)LiquidGlassSettings.OuterLensOpacity * outerProgress;
                if (outerWeight > 0f)
                {
                    var outerDisp = Displacement(sdRaw,
                        1f / Math.Max((float)LiquidGlassSettings.OuterLensHeightDips * optics.LensHeight * density, 0.0001f),
                        (float)LiquidGlassSettings.OuterLensAmountDips * optics.RefractionStrength * density);
                    var outerDepthDp = (sdRaw + outerDisp) / density;
                    var outerLod = GlassLod((float)LiquidGlassSettings.EdgeBlurDips * optics.EdgeBlurScale * density * scale *
                                            BlurOpacity(outerDepthDp));
                    LiquidGlassAtlas.TrySample(atlas, rects, baseSize, lastLevel,
                        baseX + nx * outerDisp * scale, baseY + ny * outerDisp * scale, outerLod,
                        out var or, out var og, out var ob);
                    r += (or - r) * outerWeight;
                    g += (og - g) * outerWeight;
                    b += (ob - b) * outerWeight;
                }

                // Face grade.
                (r, g, b) = FaceGrade(r, g, b, optics);

                // Ring darkens the face and extends its alpha.
                var coveredAlpha = 1f * (1f - ring) + ring;
                r *= 1f - ring;
                g *= 1f - ring;
                b *= 1f - ring;

                // Side dark-arc completion: signed S-curve around the colour.
                if (key > 0.000001f)
                {
                    var bias = -1.2f * optics.EdgeBias;
                    r *= 1f + bias * key * (3f - 2f * r);
                    g *= 1f + bias * key * (3f - 2f * g);
                    b *= 1f + bias * key * (3f - 2f * b);
                }

                // Top/bottom highlight overlay + white-hot rim.
                if (highlightMask > 0f)
                {
                    var spec = Math.Clamp(highlightMask, 0f, 1.5f);
                    var maskAlpha = Math.Min(spec, 1f);
                    var (vr, vg, vb) = VibrantMatrix(r, g, b, maskAlpha);
                    r = vr + r * (1f - maskAlpha);
                    g = vg + g * (1f - maskAlpha);
                    b = vb + b * (1f - maskAlpha);
                    var capped = Math.Min(spec, 1f);
                    var rim = (MathF.Pow(capped, 2f) * 0.55f + MathF.Pow(capped, 4f) * 0.20f) * optics.RimScale;
                    r += rim * coveredAlpha;
                    g += rim * coveredAlpha;
                    b += rim * coveredAlpha;
                }

                var finalR = Math.Clamp(r, 0f, 1f) * coverage;
                var finalG = Math.Clamp(g, 0f, 1f) * coverage;
                var finalB = Math.Clamp(b, 0f, 1f) * coverage;
                pixels[y * width + x] = new SKColor(
                    (byte)Math.Clamp(MathF.Round(finalR * 255f), 0f, 255f),
                    (byte)Math.Clamp(MathF.Round(finalG * 255f), 0f, 255f),
                    (byte)Math.Clamp(MathF.Round(finalB * 255f), 0f, 255f),
                    (byte)Math.Clamp(MathF.Round(coverage * 255f), 0f, 255f));
            }
        });

        bitmap.Pixels = pixels;
        bitmap.SetImmutable();
        return bitmap;
    }

    // ------------------------------------------------------------------ CPU twin helpers

    private static (float Sd, float Nx, float Ny) EvaluateField(LiquidGlassShape shape, SKPoint c)
    {
        if (shape.IsPolygon)
        {
            var (sd, gx, gy) = PolygonField(shape, c.X, c.Y);
            return (sd, gx, gy);
        }

        var f = RoundedField(c, new SKPoint(shape.Size.Width * 0.5f, shape.Size.Height * 0.5f), shape.CornerRadius);
        return (f.X, f.Y, f.Z);
    }

    /// <summary>Exact nativeGlassRoundedField port (rounded rect with squircle corner correction).</summary>
    private static SKPoint3 RoundedField(SKPoint point, SKPoint halfExtent, float radii)
    {
        var radius = Math.Clamp(radii, 0f, MathF.Min(halfExtent.X, halfExtent.Y));
        if (radius <= 0.000001f)
        {
            var edgeX = MathF.Abs(point.X) - halfExtent.X;
            var edgeY = MathF.Abs(point.Y) - halfExtent.Y;
            var signX = point.X < 0f ? -1f : 1f;
            var signY = point.Y < 0f ? -1f : 1f;
            var normal = edgeX > edgeY ? new SKPoint(signX, 0f) : new SKPoint(0f, signY);
            return new SKPoint3(MathF.Max(edgeX, edgeY), normal.X, normal.Y);
        }

        var expandedRadius = radius * 1.5286649465560913f;
        var curvatureX = Math.Clamp(2.8915570351735034f - 1.4457785175867517f * (halfExtent.X * 2f) / expandedRadius, 0f, 1f);
        var curvatureY = Math.Clamp(2.8915570351735034f - 1.4457785175867517f * (halfExtent.Y * 2f) / expandedRadius, 0f, 1f);
        var baseRadius = expandedRadius + (radius - expandedRadius) * MathF.Max(curvatureX, curvatureY);

        var edgeX2 = MathF.Abs(point.X) - halfExtent.X;
        var edgeY2 = MathF.Abs(point.Y) - halfExtent.Y;
        var circleX = edgeX2 + baseRadius;
        var circleY = edgeY2 + baseRadius;
        var interior = MathF.Min(MathF.Max(circleX, circleY), 0f);
        var zx = MathF.Max((edgeX2 + expandedRadius) / expandedRadius, 0f);
        var zy = MathF.Max((edgeY2 + expandedRadius) / expandedRadius, 0f);
        var largest = MathF.Max(zx, zy);
        var t = largest > 0f ? Math.Clamp(MathF.Min(zx, zy) / largest, 0f, 1f) : 0f;
        var d = MathF.Sqrt(zx * zx + zy * zy);
        var polynomial = ((((-0.926054f * t + 3.15601f) * t - 3.64122f) * t + 1.26803f) * t + 0.268531f) * t * t;
        var raw = d + 1f - 1f / (1f - polynomial * Math.Clamp(d, 0f, 1f));
        var ax = MathF.Max(1.5286649465560913f * zx - 0.528665f, 0f);
        var ay = MathF.Max(1.5286649465560913f * zy - 0.528665f, 0f);
        var alternate = 0.3458344340324402f + 0.6541655659675598f * MathF.Sqrt(ax * ax + ay * ay);
        var weight = Math.Clamp((zy > zx ? 1f : -1f) * (t - 1f) + 0.5f, 0f, 1f);
        var corrected = (raw + (alternate - raw) * curvatureX) * (1f - weight) +
                        (raw + (alternate - raw) * curvatureY) * weight;
        var distance = interior + expandedRadius * (corrected - 1f);

        var positiveX = MathF.Max(circleX, 0f);
        var positiveY = MathF.Max(circleY, 0f);
        var pnLen = MathF.Sqrt(positiveX * positiveX + positiveY * positiveY);
        var pnx = pnLen > 0.000001f ? positiveX / pnLen : 0f;
        var pny = pnLen > 0.000001f ? positiveY / pnLen : 0f;
        if (pnx + pny <= 0f)
        {
            if (circleX > circleY) { pnx = 1f; pny = 0f; }
            else { pnx = 0f; pny = 1f; }
        }
        var nx = pnx * (point.X < 0f ? -1f : 1f);
        var ny = pny * (point.Y < 0f ? -1f : 1f);
        return new SKPoint3(distance, nx, ny);
    }

    private static (float Sd, float Gx, float Gy) PolygonField(LiquidGlassShape shape, float px, float py)
    {
        var vertices = shape.Vertices;
        if (vertices.Length < 3) return (float.MaxValue, 0f, 0f);

        var nearestX = 0f;
        var nearestY = 0f;
        var minDistanceSquared = float.MaxValue;
        var sign = 1f;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            var ex = b.X - a.X;
            var ey = b.Y - a.Y;
            var wx = px - a.X;
            var wy = py - a.Y;
            var edgeLengthSquared = ex * ex + ey * ey;
            var t = edgeLengthSquared > 0f ? Math.Clamp((wx * ex + wy * ey) / edgeLengthSquared, 0f, 1f) : 0f;
            var dx = wx - ex * t;
            var dy = wy - ey * t;
            var distanceSquared = dx * dx + dy * dy;
            if (distanceSquared < minDistanceSquared)
            {
                minDistanceSquared = distanceSquared;
                nearestX = dx;
                nearestY = dy;
            }
            var c1 = py >= a.Y;
            var c2 = py < b.Y;
            var c3 = ex * wy > ey * wx;
            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) sign = -sign;
        }

        var length = MathF.Sqrt(minDistanceSquared);
        if (length <= 1e-5f) return (0f, 0f, 0f);
        return (sign * length, sign * nearestX / length, sign * nearestY / length);
    }

    private static float ShapeCoverage(float sd, float nx, float ny, float edgeAlpha)
    {
        var aa = MathF.Max(MathF.Abs(nx) + MathF.Abs(ny), 0.0001f);
        return Math.Clamp(0.5f - sd / aa, 0f, 1f) * edgeAlpha;
    }

    private static float GaussianTail(float value)
    {
        var x = Math.Clamp(value, -2f, 2f);
        var q = x * x;
        return (((0.00295448f * q - 0.03445430f) * q + 0.168213f) * q - 0.560546f) * x + 0.5f;
    }

    private static float RingCoverage(float shiftedDistance, float density, float ringScale, float clear)
    {
        var a = shiftedDistance / (5f * density) * 0.7071067811865476f;
        var b = (shiftedDistance + 4f * density) / (5f * density) * 0.7071067811865476f;
        return Math.Clamp(GaussianTail(a) - GaussianTail(b), 0f, 1f) *
               (0.10f * ringScale) * (1f - clear);
    }

    private static float HighlightAngular(float alignment, float threshold) =>
        SmoothStep(threshold, 1f, alignment);

    private static float HighlightBias(float coverage, float bias) =>
        coverage / MathF.Max(1f + bias * (1f - coverage), 0.000001f);

    private static float HighlightStrip(float depth, float height, float curvature, float aa)
    {
        var u = Math.Clamp(depth / MathF.Max(height, 0.000001f), 0f, 1f);
        var profile = (1f - curvature) + curvature * (1f - u) * (1f - u);
        return profile * Math.Clamp(depth / aa + 0.5f, 0f, 1f) *
               Math.Clamp((height - depth) / aa + 0.5f, 0f, 1f);
    }

    private static float StrokeKeyFill(float flippedX, float nx, float ny, float density, float threshold, float arcSpread)
    {
        var aa = MathF.Max(MathF.Abs(nx) + MathF.Abs(ny), 0.0001f);
        var coverage = Math.Clamp(0.5f - flippedX / aa, 0f, 1f);
        var height = 0.5333333333333333f * density;
        var strip = (1f - coverage) * Math.Clamp((height - flippedX) / aa + 0.5f, 0f, 1f);
        var key = strip * HighlightAngular(nx, threshold);
        var fill = strip * HighlightAngular(-nx, threshold);
        return HighlightBias(key, arcSpread) + HighlightBias(fill, arcSpread);
    }

    private static float CasdfHighlightCoverage(float signedDistance, float nx, float ny,
        float height, float angle, float curvature, float highlightScale)
    {
        var depth = -signedDistance;
        if (depth < -5f * height) return 0f;
        var aa = MathF.Max(MathF.Abs(nx) + MathF.Abs(ny), 0.0001f);
        var alignment = nx * MathF.Sin(angle) - ny * MathF.Cos(angle);
        var direct = HighlightStrip(depth, height * 2f, curvature, aa);
        var diffuse = HighlightStrip(depth, height * 12f, 1f, aa);
        const float spread = 0.17364817766693033f;
        const float diffuseSpread = 0.6156614753256583f;
        var key = direct * HighlightAngular(alignment, spread);
        var fill = direct * HighlightAngular(-alignment, spread);
        var diffuseKey = diffuse * HighlightAngular(alignment, diffuseSpread);
        var diffuseFill = diffuse * HighlightAngular(-alignment, diffuseSpread);
        return Math.Clamp(key + fill + HighlightBias(diffuseKey, 11.333333333333334f) +
                           HighlightBias(diffuseFill, 11.333333333333334f), 0f, 1.7f * highlightScale);
    }

    private static float Displacement(float signedDistance, float inverseHeight, float signedAmount)
    {
        var u = Math.Clamp(-signedDistance * inverseHeight, 0f, 1f);
        return signedAmount * (1f - Math.Clamp(MathF.Sqrt(u * (2f - u)), 0f, 1f));
    }

    private static float BlurOpacity(float depthDp) =>
        depthDp < -1f ? 0f : depthDp < 0f ? 0.5f * (depthDp + 1f) : 1f;

    private static float GlassLod(float radiusTexels)
    {
        var packed = MathF.Max(radiusTexels, 0f) * 1.6f;
        return MathF.Max(MathF.Log2(packed < 2f ? 1f + packed * 0.5f : packed), 0f);
    }

    private static (float R, float G, float B) FaceGrade(float r, float g, float b, in LiquidGlassParams p)
    {
        var outR = r;
        var outG = g;
        var outB = b;
        if (p.MaterialOpacity > 0f)
        {
            var cr = r;
            var cg = g;
            var cb = b;
            var lum = 0.2126f * cr + 0.7152f * cg + 0.0722f * cb;
            if (p.LuminanceRollOff > 0f)
            {
                var gain = Math.Clamp(1f - lum * p.LuminanceRollOff, 0f, 1f);
                var grey = lum * gain;
                var blend = 1f + 0.3f * (1f - gain);
                cr = grey + (cr * gain - grey) * blend;
                cg = grey + (cg * gain - grey) * blend;
                cb = grey + (cb * gain - grey) * blend;
                lum = 0.2126f * cr + 0.7152f * cg + 0.0722f * cb;
            }
            var lr = lum * (p.FaceContrast - p.FaceBrightness) + p.FaceBrightness + (cr - lum) * p.FaceSaturation;
            var lg = lum * (p.FaceContrast - p.FaceBrightness) + p.FaceBrightness + (cg - lum) * p.FaceSaturation;
            var lb = lum * (p.FaceContrast - p.FaceBrightness) + p.FaceBrightness + (cb - lum) * p.FaceSaturation;
            var mixIn = p.MaterialOpacity;
            outR = r + (lr - r) * mixIn;
            outG = g + (lg - g) * mixIn;
            outB = b + (lb - b) * mixIn;
        }
        // Apply the mask veil independently of MaterialOpacity so tuning colour grading never
        // suppresses or multiplies the user's mask density.
        if (p.FaceFillAlpha > 0f)
        {
            outR += (p.FaceFillR - outR) * p.FaceFillAlpha;
            outG += (p.FaceFillG - outG) * p.FaceFillAlpha;
            outB += (p.FaceFillB - outB) * p.FaceFillAlpha;
        }
        return (outR, outG, outB);
    }

    private static (float R, float G, float B) VibrantMatrix(float r, float g, float b, float maskAlpha)
    {
        var vr = (1.1201999187f * r - 0.1894000024f * g - 0.0189999994f * b + 0.1471000016f) * maskAlpha;
        var vg = (-0.0562999994f * r + 0.9870999455f * g - 0.0190999992f * b + 0.1471000016f) * maskAlpha;
        var vb = (-0.0562999994f * r - 0.1893000007f * g + 1.1574000120f * b + 0.1471000016f) * maskAlpha;
        if (maskAlpha > 0.000001f)
        {
            var maximum = MathF.Max(MathF.Max(vr, vg), vb);
            if (maximum > 1.2f * maskAlpha)
            {
                var scale = 1.2f * maskAlpha / maximum;
                vr *= scale;
                vg *= scale;
                vb *= scale;
            }
        }
        return (vr, vg, vb);
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        if (edge1 <= edge0) return value >= edge1 ? 1f : 0f;
        var t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // ------------------------------------------------------------------ uniforms / source

    private static void PackAtlas(LiquidGlassBackdrop backdrop, SKRuntimeEffectUniforms uniforms)
    {
        var rects = backdrop.LevelRects;
        var values = new float[LiquidGlassSettings.AtlasLevels * 4];
        if (rects is { Length: > 0 })
        {
            for (var level = 0; level < LiquidGlassSettings.AtlasLevels; level++)
            {
                var rect = rects[Math.Min(level, rects.Length - 1)];
                values[level * 4 + 0] = rect.Left;
                values[level * 4 + 1] = rect.Top;
                values[level * 4 + 2] = Math.Max(1f, rect.Width);
                values[level * 4 + 3] = Math.Max(1f, rect.Height);
            }
            uniforms["atlasBaseSize"] = new[] { backdrop.BaseSize.Width, backdrop.BaseSize.Height };
            uniforms["atlasLastLevel"] = (float)backdrop.LastLevel;
        }
        else
        {
            for (var level = 0; level < LiquidGlassSettings.AtlasLevels; level++)
            {
                values[level * 4 + 0] = 0f;
                values[level * 4 + 1] = 0f;
                values[level * 4 + 2] = backdrop.Bitmap.Width;
                values[level * 4 + 3] = backdrop.Bitmap.Height;
            }
            uniforms["atlasBaseSize"] = new[] { (float)backdrop.Bitmap.Width, (float)backdrop.Bitmap.Height };
            uniforms["atlasLastLevel"] = 0f;
        }
        uniforms["atlasRects"] = values;
    }

    private static float[] PackRing(LiquidGlassShape shape)
    {
        var vertices = shape.Vertices;
        var packed = new float[(vertices.Length + 1) * 4];
        for (var i = 0; i <= vertices.Length; i++)
        {
            var point = i < vertices.Length ? vertices[i] : vertices[0];
            packed[i * 4 + 0] = point.X;
            packed[i * 4 + 1] = point.Y;
        }
        return packed;
    }

    private static SKRuntimeEffect? EnsureEffect(ShapeKey key)
    {
        lock (Gate)
        {
            if (Effects.TryGetValue(key, out var cached)) return cached;

            SKRuntimeEffect? effect;
            try
            {
                var source = key.Polygon ? Expand(BuildSource(key.Edges)) : ShaderSource;
                effect = SKRuntimeEffect.CreateShader(source, out var errors);
                if (effect == null && !key.Polygon) CompileError = errors;
            }
            catch (Exception ex)
            {
                if (!key.Polygon) CompileError = ex.Message;
                effect = null;
            }

            Effects[key] = effect;
            return effect;
        }
    }

    private static string BuildSource(int polygonEdges)
    {
        var builder = new StringBuilder(SourceUniforms.Length + SourceFunctions.Length + SourceMain.Length +
                                       polygonEdges * 420 + 2048);
        builder.Append(SourceUniforms);
        if (polygonEdges >= 3) builder.Append($"uniform float4 verts[{polygonEdges + 1}];\n");
        builder.Append(SourceFunctions);

        if (polygonEdges >= 3)
        {
            builder.Append("float3 shapeField(float2 p) {\n");
            builder.Append(BuildPolygonField(polygonEdges));
            builder.Append("  return float3(sdRaw, grad);\n}\n");
        }
        else
        {
            builder.Append("float3 shapeField(float2 p) {\n");
            builder.Append("  return roundedField(p - size * 0.5, size * 0.5, radius);\n}\n");
        }

        builder.Append(SourceMain);
        return builder.ToString();
    }

    private static string BuildPolygonField(int edges)
    {
        var builder = new StringBuilder(edges * 420 + 512);
        builder.Append(
            """
              float sdRaw = 0.0;
              float2 grad = float2(0.0);
              {
                float2 polyNearest = float2(0.0);
                float polyMinD2 = 3.0e38;
                float polySign = 1.0;
                float2 a; float2 b; float2 e; float2 w; float ee; float t; float2 d; float d2;

            """);
        for (var i = 0; i < edges; i++)
        {
            builder.Append(
                $$"""
                      a = verts[{{i}}].xy; b = verts[{{i + 1}}].xy;
                      e = b - a; w = p - a; ee = dot(e, e);
                      t = ee > 0.0 ? clamp(dot(w, e) / ee, 0.0, 1.0) : 0.0;
                      d = w - e * t; d2 = dot(d, d);
                      if (d2 < polyMinD2) { polyMinD2 = d2; polyNearest = d; }
                      if ((p.y >= a.y && p.y < b.y && e.x * w.y > e.y * w.x) ||
                          (p.y < a.y && p.y >= b.y && e.x * w.y <= e.y * w.x)) polySign = -polySign;

                """);
        }
        builder.Append(
            """
                float polyLength = sqrt(polyMinD2);
                sdRaw = polySign * polyLength;
                grad = polyLength > 1e-5 ? polySign * polyNearest / polyLength : float2(0.0);
              }

            """);
        return builder.ToString();
    }

    private const string SourceUniforms =
        """
        uniform float2 size;
        uniform float radius;
        uniform float density;
        uniform float2 destOrigin;
        uniform float destToRender;
        uniform float2 srcOrigin;
        uniform float srcScale;
        uniform float4 atlasRects[7];
        uniform float2 atlasBaseSize;
        uniform float atlasLastLevel;
        uniform float fillMinW;
        uniform float fillMaxW;
        uniform float fillMixW;
        uniform float faceSat;
        uniform float faceBright;
        uniform float faceContrast;
        uniform float faceFillA;
        uniform float3 faceFillRgb;
        uniform float luminanceRollOff;
        uniform float materialOpacity;
        uniform float keyThreshold;
        uniform float rimScale;
        uniform float highlightScale;
        uniform float ringScale;
        uniform float edgeBias;
        uniform float arcSpread;
        uniform float topHighlightStrength;
        uniform float topHighlightAngle;
        uniform float edgeAlpha;
        uniform float clearFraction;
        uniform float refractionStrength;
        uniform float lensHeight;
        uniform float chromaticDispersion;
        uniform float edgeBlurScale;
        uniform shader content;

        """;

    private const string SourceFunctions =
        """
        float smoothStep(float edge0, float edge1, float x) {
          float span = max(edge1 - edge0, 1e-5);
          float t = clamp((x - edge0) / span, 0.0, 1.0);
          return t * t * (3.0 - 2.0 * t);
        }

        float2 safeNormal(float2 v) {
          return v / max(length(v), 0.000001);
        }

        float3 roundedField(float2 point, float2 halfExtent, float radii) {
          float radius = clamp(radii, 0.0, min(halfExtent.x, halfExtent.y));
          if (radius <= 0.000001) {
            float2 edge = abs(point) - halfExtent;
            float2 signs = float2(point.x < 0.0 ? -1.0 : 1.0, point.y < 0.0 ? -1.0 : 1.0);
            float2 normal = signs * (edge.x > edge.y ? float2(1.0, 0.0) : float2(0.0, 1.0));
            return float3(max(edge.x, edge.y), normal);
          }
          float r = max(abs(radius), 0.001);
          float2 extent = halfExtent;
          float expandedRadius = r * 1.5286649465560913;
          float2 curvature = clamp(2.8915570351735034 -
            1.4457785175867517 * (extent * 2.0) / expandedRadius, 0.0, 1.0);
          float baseRadius = mix(expandedRadius, r, max(curvature.x, curvature.y));
          float2 edge = abs(point) - extent;
          float2 circle = edge + baseRadius;
          float interior = min(max(circle.x, circle.y), 0.0);
          float2 z = max((edge + expandedRadius) / expandedRadius, 0.0);
          float largest = max(z.x, z.y);
          float t = largest > 0.0 ? clamp(min(z.x, z.y) / largest, 0.0, 1.0) : 0.0;
          float d = length(z);
          float polynomial = ((((-0.926054 * t + 3.15601) * t - 3.64122) * t +
            1.26803) * t + 0.268531) * t * t;
          float raw = d + 1.0 - 1.0 / (1.0 - polynomial * clamp(d, 0.0, 1.0));
          float alternate = 0.3458344340324402 +
            0.6541655659675598 * length(max(1.5286649465560913 * z - 0.528665, 0.0));
          float weight = clamp((z.y > z.x ? 1.0 : -1.0) * (t - 1.0) + 0.5, 0.0, 1.0);
          float corrected = mix(mix(raw, alternate, curvature.x), mix(raw, alternate, curvature.y), weight);
          float distance = interior + expandedRadius * (corrected - 1.0);
          float2 positiveNormal = safeNormal(max(circle, 0.0));
          if (positiveNormal.x + positiveNormal.y <= 0.0) {
            positiveNormal = circle.x > circle.y ? float2(1.0, 0.0) : float2(0.0, 1.0);
          }
          float2 normal = positiveNormal * float2(point.x < 0.0 ? -1.0 : 1.0, point.y < 0.0 ? -1.0 : 1.0);
          return float3(distance, normal);
        }

        float4 atlasRect(float level) {
          float4 r = atlasRects[0];
          if (level > 0.5) r = atlasRects[1];
          if (level > 1.5) r = atlasRects[2];
          if (level > 2.5) r = atlasRects[3];
          if (level > 3.5) r = atlasRects[4];
          if (level > 4.5) r = atlasRects[5];
          if (level > 5.5) r = atlasRects[6];
          return r;
        }

        float3 sampleAtlasLevel(float2 baseCoord, float level) {
          float4 r = atlasRect(level);
          float2 local = baseCoord * (r.zw / max(atlasBaseSize, float2(1.0)));
          local = clamp(local, float2(0.5), max(r.zw - float2(0.5), float2(0.5)));
          return float3(content.eval(r.xy + local).rgb);
        }

        float3 sampleAtlas(float2 baseCoord, float lod) {
          float l = clamp(lod, 0.0, atlasLastLevel);
          float lo = floor(l);
          float f = l - lo;
          float3 a = sampleAtlasLevel(baseCoord, lo);
          if (f > 0.0001) {
            float3 b = sampleAtlasLevel(baseCoord, lo + 1.0);
            return mix(a, b, f);
          }
          return a;
        }

        float glassLod(float radiusTexels) {
          float packedRadius = max(radiusTexels, 0.0) * 1.6;
          return max(log2(packedRadius < 2.0 ? 1.0 + packedRadius * 0.5 : packedRadius), 0.0);
        }

        float displacement(float signedDistance, float inverseHeight, float signedAmount) {
          float u = clamp(-signedDistance * inverseHeight, 0.0, 1.0);
          return signedAmount * (1.0 - clamp(sqrt(u * (2.0 - u)), 0.0, 1.0));
        }

        float blurOpacity(float depthDp) {
          if (depthDp < -1.0) return 0.0;
          if (depthDp < 0.0) return 0.5 * (depthDp + 1.0);
          return 1.0;
        }

        float gaussianTail(float value) {
          float x = clamp(value, -2.0, 2.0);
          float q = x * x;
          return (((0.00295448 * q - 0.03445430) * q + 0.168213) * q - 0.560546) * x + 0.5;
        }

        float ringCoverage(float shiftedDistance, float ringDensity, float ringScaleValue, float clear) {
          float a = shiftedDistance / (5.0 * ringDensity) * 0.7071067811865476;
          float b = (shiftedDistance + 4.0 * ringDensity) / (5.0 * ringDensity) * 0.7071067811865476;
          return clamp(gaussianTail(a) - gaussianTail(b), 0.0, 1.0)
            * (0.10 * ringScaleValue) * (1.0 - clear);
        }

        float highlightAngular(float alignment, float threshold) {
          return smoothstep(threshold, 1.0, alignment);
        }

        float highlightBias(float coverage, float bias) {
          return coverage / max(1.0 + bias * (1.0 - coverage), 0.000001);
        }

        float highlightStrip(float depth, float height, float curvature, float aa) {
          float u = clamp(depth / max(height, 0.000001), 0.0, 1.0);
          float profile = mix(1.0, (1.0 - u) * (1.0 - u), curvature);
          return profile * clamp(depth / aa + 0.5, 0.0, 1.0)
            * clamp((height - depth) / aa + 0.5, 0.0, 1.0);
        }

        float shapeCoverage(float signedDistance, float2 normal, float shapeAlpha) {
          float aa = max(abs(normal.x) + abs(normal.y), 0.0001);
          return clamp(0.5 - signedDistance / aa, 0.0, 1.0) * shapeAlpha;
        }

        float strokeKeyFill(float3 field, float strokeDensity, float shapeAlpha, float threshold, float bias) {
          float aa = max(abs(field.y) + abs(field.z), 0.0001);
          float coverage = shapeCoverage(field.x, field.yz, shapeAlpha);
          float height = 0.5333333333333333 * strokeDensity;
          float strip = (1.0 - coverage) * clamp((height - field.x) / aa + 0.5, 0.0, 1.0) * shapeAlpha;
          float key = strip * highlightAngular(field.y, threshold);
          float fill = strip * highlightAngular(-field.y, threshold);
          return highlightBias(key, bias) + highlightBias(fill, bias);
        }

        float casdfHighlightCoverage(float signedDistance, float2 gradient,
            float height, float angle, float curvature) {
          float depth = -signedDistance;
          if (depth < -5.0 * height) return 0.0;
          float2 normal = normalize(gradient);
          float aa = max(abs(normal.x) + abs(normal.y), 0.0001);
          float alignment = dot(normal, float2(sin(angle), -cos(angle)));
          float direct = highlightStrip(depth, height * 2.0, curvature, aa);
          float diffuse = highlightStrip(depth, height * 12.0, 1.0, aa);
          float spread = cos(1.3962634015954636);
          float diffuseSpread = cos(1.3962634015954636 * 0.65);
          float key = direct * highlightAngular(alignment, spread);
          float fill = direct * highlightAngular(-alignment, spread);
          float diffuseKey = diffuse * highlightAngular(alignment, diffuseSpread);
          float diffuseFill = diffuse * highlightAngular(-alignment, diffuseSpread);
          return clamp(key + fill + highlightBias(diffuseKey, 11.333333333333334)
            + highlightBias(diffuseFill, 11.333333333333334), 0.0, 1.7 * highlightScale);
        }

        vec4 vibrantMatrix(vec4 mask, vec4 sampled) {
          vec4 inputColor = vec4(sampled.rgb / max(sampled.a, 0.000001), sampled.a);
          float3 rgb = float3(
            dot(float4(1.1201999187, -0.1894000024, -0.0189999994, 0.0), inputColor),
            dot(float4(-0.0562999994, 0.9870999455, -0.0190999992, 0.0), inputColor),
            dot(float4(-0.0562999994, -0.1893000007, 1.1574000120, 0.0), inputColor)
          ) + float3(0.1471000016);
          vec4 result = vec4(rgb, 1.0) * mask.a;
          if (result.a > 0.000001) {
            float3 straight = result.rgb / result.a;
            float maximum = max(max(straight.r, straight.g), straight.b);
            if (maximum > 1.2) straight *= 1.2 / maximum;
            result.rgb = straight * result.a;
          }
          return result;
        }

        vec4 faceGrade(vec4 sampled) {
          vec3 color = sampled.rgb;
          if (materialOpacity > 0.0) {
            vec3 c = color;
            float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
            if (luminanceRollOff > 0.0) {
              float gain = clamp(1.0 - lum * luminanceRollOff, 0.0, 1.0);
              c = mix(vec3(lum * gain), c * gain, 1.0 + 0.3 * (1.0 - gain));
              lum = dot(c, float3(0.2126, 0.7152, 0.0722));
            }
            c = lum * (faceContrast - faceBright) + faceBright + (c - lum) * faceSat;
            color = mix(color, c, materialOpacity);
          }
          if (faceFillA > 0.0) {
            color = mix(color, faceFillRgb, faceFillA);
          }
          return vec4(color, sampled.a);
        }

        """;

    private const string SourceMain =
        """
        half4 main(float2 fragCoord) {
          float2 p = (fragCoord - destOrigin) * destToRender;
          float3 field = shapeField(p);
          float coverage = shapeCoverage(field.x, field.yz, edgeAlpha);
          if (coverage <= 0.0001) return half4(0.0);

          float ring = 0.0;
          if (field.x >= -36.0 * density && edgeAlpha > 0.0) {
            float3 shifted = shapeField(p - float2(0.0, 8.0 * density));
            ring = ringCoverage(shifted.x, density, ringScale, clearFraction) * edgeAlpha;
          }

          float key = 0.0;
          if (field.x >= -0.85 * density - 1.0 && edgeAlpha > 0.0) {
            key = strokeKeyFill(float3(-field.x, field.yz), density * 1.6, 1.0, keyThreshold, arcSpread) * edgeAlpha;
          }

          float highlightMask = 0.0;
          if (topHighlightStrength > 0.0 && -field.x < 8.0 * density + 1.0) {
            highlightMask = casdfHighlightCoverage(field.x, field.yz, density, topHighlightAngle, 0.75) * topHighlightStrength;
          }

          float2 baseCoord = (srcOrigin + p) * srcScale;

          // Inner lens: 12.5 DIP height, -25 DIP peak inward displacement + optional RGB prism dispersion.
          float innerDisp = displacement(field.x, 1.0 / max(12.5 * lensHeight * density, 0.0001), -25.0 * refractionStrength * density);
          float innerDepthDp = (field.x + innerDisp) / density;
          float innerLod = glassLod(5.0 * edgeBlurScale * density * srcScale * blurOpacity(innerDepthDp));
          float3 color;
          if (chromaticDispersion > 0.001 && abs(innerDisp) > 0.01) {
            float dispFactor = chromaticDispersion * 0.14;
            float rCh = sampleAtlas(baseCoord + field.yz * innerDisp * (1.0 + dispFactor) * srcScale, innerLod).r;
            float gCh = sampleAtlas(baseCoord + field.yz * innerDisp * srcScale, innerLod).g;
            float bCh = sampleAtlas(baseCoord + field.yz * innerDisp * (1.0 - dispFactor) * srcScale, innerLod).b;
            color = float3(rCh, gCh, bCh);
          } else {
            color = sampleAtlas(baseCoord + field.yz * innerDisp * srcScale, innerLod);
          }

          // Fill layer: 8 DIP blur sampled at two diagonally-offset points.
          if (fillMinW > 0.0 || fillMaxW > 0.0 || fillMixW > 0.0) {
            float fillLod = glassLod(8.0 * density * srcScale);
            float off = fillLod * 0.25;
            float3 fill = (sampleAtlas(baseCoord - float2(off, off), fillLod) +
                           sampleAtlas(baseCoord + float2(off, off), fillLod)) * 0.5;
            color = fillMinW * min(color, fill) + fillMaxW * max(color, fill)
              + (1.0 - fillMinW - fillMaxW) * color;
            color = mix(color, fill, fillMixW);
          }

          // Outer lens: 16 DIP height/amount, active over the last DIP at the silhouette.
          float outerProgress = clamp((field.x + density) / max(density, 0.0001), 0.0, 1.0);
          float outerOpacity = 0.6 * outerProgress;
          if (outerOpacity > 0.0) {
            float outerDisp = displacement(field.x, 1.0 / max(16.0 * lensHeight * density, 0.0001), 16.0 * refractionStrength * density);
            float outerDepthDp = (field.x + outerDisp) / density;
            float outerLod = glassLod(5.0 * edgeBlurScale * density * srcScale * blurOpacity(outerDepthDp));
            float3 outer = sampleAtlas(baseCoord + field.yz * outerDisp * srcScale, outerLod);
            color = mix(color, outer, outerOpacity);
          }

          float3 original = sampleAtlas(baseCoord, 0.0);
          float4 filtered = float4(color, 1.0);

          vec4 faceResult = faceGrade(filtered);
          vec4 covered = faceResult;
          covered.rgb *= 1.0 - ring;
          covered.a = covered.a * (1.0 - ring) + ring;

          vec4 completed = covered;
          if (key > 0.000001) {
            float bias = -1.2 * edgeBias;
            vec3 baseRgb = completed.rgb;
            vec3 darkened = baseRgb * (1.0 + bias * key * (3.0 - 2.0 * baseRgb));
            completed = vec4(darkened, covered.a);
          }

          if (highlightMask > 0.0) {
            float specular = clamp(highlightMask, 0.0, 1.5);
            vec3 actual = completed.rgb + (1.0 - completed.a) * original;
            vec4 light = vibrantMatrix(vec4(0.0, 0.0, 0.0, min(specular, 1.0)), vec4(actual, 1.0));
            completed = light + completed * (1.0 - light.a);
            float capped = min(specular, 1.0);
            float rim = (pow(capped, 2.0) * 0.55 + pow(capped, 4.0) * 0.20) * rimScale;
            completed.rgb += rim * completed.a;
          }

          vec3 glassColor = clamp(completed.rgb, 0.0, 1.0);
          return half4(half3(glassColor * coverage), half(coverage));
        }
        """;

    private static string Expand(string raw) => raw;
}
