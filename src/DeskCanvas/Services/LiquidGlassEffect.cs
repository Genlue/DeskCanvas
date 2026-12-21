using System;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services.LiquidGlass;

namespace DeskCanvas.Services;

/// <summary>
/// Adapter between a widget <see cref="LiquidGlassRenderer.Frame"/> and the reusable
/// <see cref="LiquidGlassPass"/> core.
/// <para>
/// The material itself — its SkSL, its shape handling, its HyperAppleGlass optics — lives in
/// <see cref="LiquidGlassPass"/>. This type only translates: a frame plus the theme's optics become
/// a <see cref="LiquidGlassBackdrop"/> and a <see cref="LiquidGlassParams"/>. Anything that wants
/// glass without a widget frame (a popup, a canvas item, a one-off render) should call the core
/// directly and skip this.
/// </para>
/// </summary>
public static class LiquidGlassEffect
{
    /// <summary>True when the runtime shader compiles on this build. Always check this before selecting the GPU path.</summary>
    public static bool IsSupported => LiquidGlassPass.IsSupported;

    /// <summary>The compilation error, when <see cref="IsSupported"/> is false.</summary>
    public static string? CompileError => LiquidGlassPass.CompileError;

    /// <summary>Every value the shader needs, derived from the frame and the 液态玻璃 optics.</summary>
    public readonly record struct Params(
        float Width, float Height, float Radius,
        float DestOriginX, float DestOriginY, float DestToRender,
        float SourceOriginX, float SourceOriginY, float SourceScale,
        float Density,
        float FillMinWeight, float FillMaxWeight, float FillMixWeight,
        float FaceSaturation, float FaceBrightness, float FaceContrast, float FaceFillAlpha,
        float FaceFillR, float FaceFillG, float FaceFillB,
        float LuminanceRollOff, float MaterialOpacity, float KeyThreshold,
        float RimScale, float HighlightScale, float RingScale, float EdgeBias, float ArcSpread,
        float TopHighlightStrength = 1f, float TopHighlightAngle = 0f, float EdgeAlpha = 1f,
        float ClearFraction = 0f,
        float RefractionStrength = 1f, float LensHeight = 1f, float ChromaticDispersion = 0f, float EdgeBlurScale = 1f);

    /// <summary>
    /// Mirror of the GPU uniform block for one frame. <paramref name="sourceScale"/> converts render
    /// pixels to base-level backdrop texels. <paramref name="regionX"/> / <paramref name="regionY"/>
    /// are the backdrop atlas's desktop-space origin.
    /// </summary>
    public static Params BuildParams(LiquidGlassRenderer.Frame frame, float sourceScale,
        float destWidth = 0f, float destHeight = 0f, int regionX = 0, int regionY = 0)
    {
        var width = frame.Width;
        var height = frame.Height;
        if (destWidth <= 0f || destHeight <= 0f)
        {
            destWidth = width;
            destHeight = height;
        }
        var destToRender = width / destWidth;
        var minSide = Math.Min(width, height);
        var radius = Math.Clamp(frame.Radius * frame.Scale, 0f, minSide * 0.5f);
        var core = LiquidGlassParams.FromSettings(frame.Theme.EffectiveLiquidGlass, frame.Scale, frame.Dark).Normalized();

        if (frame.Theme.IsTinted)
        {
            var tint = frame.Theme.EffectiveTint;
            var baseTint = ThemeResourceHelper.ResolveEffectiveTintBaseColor(tint.ColorHex, WallpaperThemeService.LatestPalette);
            var recipe = ThemeResourceHelper.ComputeTintedGlassRecipe(baseTint, tint.Strength, frame.Dark);
            var tr = recipe.SurfaceTint.R / 255f;
            var tg = recipe.SurfaceTint.G / 255f;
            var tb = recipe.SurfaceTint.B / 255f;

            // Blend the tinted wash directly into the HyperAppleGlass face fill so both GPU SkSL and CPU
            // fallback render genuine colored optical glass while preserving refraction and specular highlights.
            var fillAlpha = Math.Clamp(Math.Max(core.FaceFillAlpha, recipe.SurfaceTintAlpha), 0f, 0.62f);
            var colorWeight = Math.Clamp(0.55f + (float)tint.Strength * 0.40f, 0.55f, 0.95f);
            core = (core with
            {
                FaceSaturation = core.FaceSaturation * recipe.SaturationScale,
                FaceFillAlpha = fillAlpha,
                FaceFillR = core.FaceFillR + (tr - core.FaceFillR) * colorWeight,
                FaceFillG = core.FaceFillG + (tg - core.FaceFillG) * colorWeight,
                FaceFillB = core.FaceFillB + (tb - core.FaceFillB) * colorWeight,
            }).Normalized();
        }

        return new Params(
            Width: width, Height: height, Radius: radius,
            DestOriginX: 0f, DestOriginY: 0f, DestToRender: destToRender,
            SourceOriginX: frame.DesktopX - regionX,
            SourceOriginY: frame.DesktopY - regionY,
            SourceScale: sourceScale > 0f ? sourceScale : 1f,
            Density: core.Density,
            FillMinWeight: core.FillMinWeight,
            FillMaxWeight: core.FillMaxWeight,
            FillMixWeight: core.FillMixWeight,
            FaceSaturation: core.FaceSaturation,
            FaceBrightness: core.FaceBrightness,
            FaceContrast: core.FaceContrast,
            FaceFillAlpha: core.FaceFillAlpha,
            FaceFillR: core.FaceFillR,
            FaceFillG: core.FaceFillG,
            FaceFillB: core.FaceFillB,
            LuminanceRollOff: core.LuminanceRollOff,
            MaterialOpacity: core.MaterialOpacity,
            KeyThreshold: core.KeyThreshold,
            RimScale: core.RimScale,
            HighlightScale: core.HighlightScale,
            RingScale: core.RingScale,
            EdgeBias: core.EdgeBias,
            ArcSpread: core.ArcSpread,
            TopHighlightStrength: core.TopHighlightStrength,
            TopHighlightAngle: core.TopHighlightAngle,
            EdgeAlpha: core.EdgeAlpha,
            ClearFraction: core.ClearFraction,
            RefractionStrength: core.RefractionStrength,
            LensHeight: core.LensHeight,
            ChromaticDispersion: core.ChromaticDispersion,
            EdgeBlurScale: core.EdgeBlurScale);
    }

    /// <summary>The core parameters this frame's optics describe.</summary>
    public static LiquidGlassParams ToCoreParams(in Params p) => new LiquidGlassParams
    {
        Density = p.Density,
        FillMinWeight = p.FillMinWeight,
        FillMaxWeight = p.FillMaxWeight,
        FillMixWeight = p.FillMixWeight,
        FaceSaturation = p.FaceSaturation,
        FaceBrightness = p.FaceBrightness,
        FaceContrast = p.FaceContrast,
        FaceFillAlpha = p.FaceFillAlpha,
        FaceFillR = p.FaceFillR,
        FaceFillG = p.FaceFillG,
        FaceFillB = p.FaceFillB,
        LuminanceRollOff = p.LuminanceRollOff,
        MaterialOpacity = p.MaterialOpacity,
        KeyThreshold = p.KeyThreshold,
        RimScale = p.RimScale,
        HighlightScale = p.HighlightScale,
        RingScale = p.RingScale,
        EdgeBias = p.EdgeBias,
        ArcSpread = p.ArcSpread,
        TopHighlightStrength = p.TopHighlightStrength,
        TopHighlightAngle = p.TopHighlightAngle,
        EdgeAlpha = p.EdgeAlpha,
        ClearFraction = p.ClearFraction,
        RefractionStrength = p.RefractionStrength,
        LensHeight = p.LensHeight,
        ChromaticDispersion = p.ChromaticDispersion,
        EdgeBlurScale = p.EdgeBlurScale
    }.Normalized();

    /// <summary>The single-level backdrop this frame's sampling describes.</summary>
    public static LiquidGlassBackdrop ToBackdrop(SKBitmap source, in Params p) =>
        new(source, p.SourceOriginX, p.SourceOriginY, p.SourceScale);

    /// <summary>Build a shader for one card with a plain single-level backdrop.</summary>
    public static SKShader? Create(SKBitmap source, in Params p) => Create(source, p, null);

    /// <summary>Build a shader for one card with an explicit outline against a plain backdrop.</summary>
    public static SKShader? Create(SKBitmap source, in Params p, LiquidGlassShape? outline)
    {
        if (source == null) return null;
        var shape = outline ?? LiquidGlassShape.RoundedRect(new SKSize(p.Width, p.Height), p.Radius);
        return LiquidGlassPass.CreateShader(ToBackdrop(source, p), shape, ToCoreParams(p),
            new SKPoint(p.DestOriginX, p.DestOriginY), p.DestToRender);
    }

    /// <summary>Build a shader for one card against a cached backdrop atlas (the production path).</summary>
    internal static SKShader? Create(GlassSource source, in Params p, LiquidGlassShape? outline = null)
    {
        if (source == null) return null;
        var shape = outline ?? LiquidGlassShape.RoundedRect(new SKSize(p.Width, p.Height), p.Radius);
        var backdrop = new LiquidGlassBackdrop(
            source.Backdrop, new SKPoint(p.SourceOriginX, p.SourceOriginY), p.SourceScale,
            source.LevelRects, source.BaseSize, source.LastLevel)
        {
            // Shared across every material built from this source so the atlas GPU texture is
            // uploaded once per capture, never once per redraw (see LiquidGlassBackdrop.
            // ContentShader).
            ContentShader = source.ContentShader
        };
        return LiquidGlassPass.CreateShader(backdrop, shape, ToCoreParams(p),
            new SKPoint(p.DestOriginX, p.DestOriginY), p.DestToRender);
    }

    /// <summary>The optical model's SkSL source, for diagnostics.</summary>
    public static string SourceForDiagnostics => LiquidGlassPass.ShaderSource;
}
