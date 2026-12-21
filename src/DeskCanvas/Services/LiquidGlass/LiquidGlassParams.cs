using System;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services.LiquidGlass;

/// <summary>
/// Resolved uniform values for one HyperAppleGlass draw: the material recipe already mapped from
/// <see cref="LiquidGlassSettings"/> for a light or dark appearance, plus the DPI scale that turns
/// the DIP optical constants into render pixels. Shared by the GPU shader (<see cref="LiquidGlassPass"/>)
/// and its CPU twin so both evaluate the same numbers.
/// </summary>
public readonly record struct LiquidGlassParams
{
    /// <summary>Render pixels per DIP (the frame's scale). All geometric DIP constants multiply by this.</summary>
    public float Density { get; init; }

    /// <summary>Fill layer weights: darken (min) weight, lighten (max) weight, fill mix weight.</summary>
    public float FillMinWeight { get; init; }
    public float FillMaxWeight { get; init; }
    public float FillMixWeight { get; init; }

    /// <summary>Face grade: saturation, brightness lift, contrast, and the tinted fill veil.</summary>
    public float FaceSaturation { get; init; }
    public float FaceBrightness { get; init; }
    public float FaceContrast { get; init; }
    public float FaceFillAlpha { get; init; }
    public float FaceFillR { get; init; }
    public float FaceFillG { get; init; }
    public float FaceFillB { get; init; }

    /// <summary>Dark-appearance luminance roll-off before the face grade (0 = none).</summary>
    public float LuminanceRollOff { get; init; }

    /// <summary>How strongly the face grade replaces the filtered backdrop (0…1).</summary>
    public float MaterialOpacity { get; init; }

    /// <summary>Side-stroke angular threshold, <c>cos(lightAngle)</c>.</summary>
    public float KeyThreshold { get; init; }

    /// <summary>White-hot rim multiplier (native default 1.2).</summary>
    public float RimScale { get; init; }

    /// <summary>Top/bottom highlight mask scale (native default 0.30 → mask cap 0.51).</summary>
    public float HighlightScale { get; init; }

    /// <summary>Offset ring-shadow multiplier (native default 0.46 → coefficient 0.046).</summary>
    public float RingScale { get; init; }

    /// <summary>Side dark-arc bias (native default 0.25 → negative color bias).</summary>
    public float EdgeBias { get; init; }

    /// <summary>Side-stroke angular falloff bias (native default 0.5).</summary>
    public float ArcSpread { get; init; }

    /// <summary>Top highlight strength (1.0 = the standard symmetric top/bottom glow).</summary>
    public float TopHighlightStrength { get; init; }

    /// <summary>Top highlight light angle in radians (0 = pointing straight up).</summary>
    public float TopHighlightAngle { get; init; }

    /// <summary>Shape edge alpha (1.0 = full glass coverage; the system clear fraction is 0).</summary>
    public float EdgeAlpha { get; init; }

    /// <summary>Clear fraction subtracted from the lens fill (0 for the standard material).</summary>
    public float ClearFraction { get; init; }

    /// <summary>Inner/outer lens refraction displacement multiplier (1.0 = baseline).</summary>
    public float RefractionStrength { get; init; }

    /// <summary>Inner/outer lens bezel width multiplier (1.0 = baseline).</summary>
    public float LensHeight { get; init; }

    /// <summary>RGB chromatic dispersion strength along refracted ray (0.0 = off).</summary>
    public float ChromaticDispersion { get; init; }

    /// <summary>Edge refraction blur radius multiplier (1.0 = baseline).</summary>
    public float EdgeBlurScale { get; init; }

    /// <summary>Native baseline recipe (light, DPR 1).</summary>
    public static LiquidGlassParams Default => FromSettings(new LiquidGlassSettings(), 1f, false);

    /// <summary>Map the persisted optics settings into the resolved uniform set.</summary>
    public static LiquidGlassParams FromSettings(LiquidGlassSettings settings, float density, bool dark)
    {
        var s = (settings ?? new LiquidGlassSettings()).Normalize();
        var recipe = s.Recipe(dark);
        return new LiquidGlassParams
        {
            Density = float.IsFinite(density) && density > 0f ? density : 1f,
            FillMinWeight = recipe.FillMinWeight,
            FillMaxWeight = recipe.FillMaxWeight,
            FillMixWeight = recipe.FillMixWeight,
            FaceSaturation = recipe.FaceSaturation,
            FaceBrightness = recipe.FaceBrightness,
            FaceContrast = recipe.FaceContrast,
            FaceFillAlpha = recipe.FaceFillAlpha,
            FaceFillR = recipe.FaceFillR,
            FaceFillG = recipe.FaceFillG,
            FaceFillB = recipe.FaceFillB,
            LuminanceRollOff = recipe.LuminanceRollOff,
            MaterialOpacity = recipe.MaterialOpacity,
            KeyThreshold = recipe.KeyThreshold,
            RimScale = (float)s.RimScale01,
            HighlightScale = (float)s.HighlightScale01,
            RingScale = (float)s.RingScale01,
            EdgeBias = (float)s.EdgeBias01,
            ArcSpread = (float)s.ArcSpread01,
            TopHighlightStrength = 1f,
            TopHighlightAngle = 0f,
            EdgeAlpha = 1f,
            ClearFraction = 0f,
            RefractionStrength = (float)s.RefractionStrength01,
            LensHeight = (float)s.LensHeight01,
            ChromaticDispersion = (float)s.ChromaticDispersion01,
            EdgeBlurScale = (float)s.EdgeBlurScale01
        };
    }

    /// <summary>Clamp every value into a finite, usable range so a bad settings file cannot break the shader.</summary>
    public LiquidGlassParams Normalized() => this with
    {
        Density = float.IsFinite(Density) && Density > 0f ? Density : 1f,
        FillMinWeight = Finite(FillMinWeight, 0f, 1f, 0f),
        FillMaxWeight = Finite(FillMaxWeight, 0f, 1f, 0f),
        FillMixWeight = Finite(FillMixWeight, 0f, 1f, 0f),
        FaceSaturation = Finite(FaceSaturation, 0f, 4f, 1f),
        FaceBrightness = Finite(FaceBrightness, -1f, 2f, 0f),
        FaceContrast = Finite(FaceContrast, 0f, 4f, 1f),
        FaceFillAlpha = Finite(FaceFillAlpha, 0f, 1f, 0f),
        FaceFillR = Finite(FaceFillR, 0f, 1f, 1f),
        FaceFillG = Finite(FaceFillG, 0f, 1f, 1f),
        FaceFillB = Finite(FaceFillB, 0f, 1f, 1f),
        LuminanceRollOff = Finite(LuminanceRollOff, 0f, 2f, 0f),
        MaterialOpacity = Finite(MaterialOpacity, 0f, 1f, 1f),
        KeyThreshold = Finite(KeyThreshold, -1f, 1f, -0.2756f),
        RimScale = Finite(RimScale, 0f, 2f, 1.2f),
        HighlightScale = Finite(HighlightScale, 0f, 2f, 0.3f),
        RingScale = Finite(RingScale, 0f, 2f, 0.46f),
        EdgeBias = Finite(EdgeBias, 0f, 2f, 0.25f),
        ArcSpread = Finite(ArcSpread, 0f, 2f, 0.5f),
        TopHighlightStrength = Finite(TopHighlightStrength, 0f, 2f, 1f),
        TopHighlightAngle = float.IsFinite(TopHighlightAngle) ? TopHighlightAngle : 0f,
        EdgeAlpha = Finite(EdgeAlpha, 0f, 1f, 1f),
        ClearFraction = Finite(ClearFraction, 0f, 1f, 0f),
        RefractionStrength = Finite(RefractionStrength, 0f, 2f, 1f),
        LensHeight = Finite(LensHeight, 0.4f, 2f, 1f),
        ChromaticDispersion = Finite(ChromaticDispersion, 0f, 2f, 0f),
        EdgeBlurScale = Finite(EdgeBlurScale, 0f, 2f, 1f)
    };

    private static float Finite(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>
/// The surface's coating: no longer a separate painted layer. Kept as a tiny value type for hosts
/// that still talk about the card colour; in the HyperAppleGlass recipe the face tint/fill plays
/// this role and no second rectangle is painted behind the glass.
/// </summary>
public readonly record struct LiquidGlassCoating(SkiaSharp.SKColor Color, float Strength)
{
    public static LiquidGlassCoating None => new(SkiaSharp.SKColors.Transparent, 0f);

    public LiquidGlassCoating Normalized() => this with
    {
        Strength = double.IsFinite(Strength) ? Math.Clamp(Strength, 0f, 1f) : 0f
    };
}
