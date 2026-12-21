namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// Static optics of the 液态玻璃 material (<see cref="SurfaceStyle.LiquidGlass"/>), a direct port of
/// HyperAppleGlass / Glasmio's liquid-glass optical model:
/// <list type="bullet">
///   <item><description><b>Combined surface field</b> — rounded-rect signed distance + normal.</description></item>
///   <item><description><b>Dual lens refraction</b> — a 12.5 DIP inner lens (25 DIP displacement) plus
///   a 16 DIP outer lens confined to the last 1 DIP at the silhouette.</description></item>
///   <item><description><b>Mip-atlas sampling</b> — sharp inner ray, distance-scaled edge blur and a
///   8 DIP two-tap fill blur, combined by min/max/mix weights driven by <see cref="Clarity"/>.</description></item>
///   <item><description><b>Face grade</b> — luminance roll-off, saturation/brightness/contrast and a
///   tinted fill veil, for light and dark appearances.</description></item>
///   <item><description><b>Ring shadow</b> — the shape silhouette shifted down 8 DIP and blurred by a
///   Gaussian-tail band.</description></item>
///   <item><description><b>Side dark arcs</b> — a thin inner stroke selected by the horizontal normal
///   and darkened by a signed S-curve.</description></item>
///   <item><description><b>Top/bottom highlights</b> — a 2 DIP direct strip plus a 12 DIP diffuse
///   glow, selected by the vertical normal, then a vibrant matrix and white-hot rim.</description></item>
/// </list>
/// All knobs are percentages where 100 = the recipe's baseline (except <see cref="Clarity"/> which
/// is the 0-100 clarity/tint axis and <see cref="BackdropClarity"/> which is the sampling resolution).
/// </summary>
/// <param name="Clarity">通透度 (0-100, default 72): 0 = clearest (less fill/tint), 100 = most tinted.</param>
/// <param name="FaceOpacity">材质不透明度 (0-100%, default 100): how strongly the face grade replaces the backdrop.</param>
/// <param name="FaceGain">面层亮度 (0-200%, default 100): scales the face brightness lift.</param>
/// <param name="FaceFill">面层填充 (0-200%, default 100): scales the face's tinted fill veil only.</param>
/// <param name="RimScale">镜面亮边 (0-200%, default 120): scales the white-hot highlight rim.</param>
/// <param name="HighlightScale">高光强度 (0-200%, default 30): caps the top/bottom highlight mask at 1.7×.</param>
/// <param name="RingScale">环形弥散 (0-200%, default 46): scales the offset ring shadow.</param>
/// <param name="EdgeBias">边缘暗弧 (0-200%, default 25): scales the side darkening S-curve (0 removes the black arcs).</param>
/// <param name="ArcSpread">暗弧扩散 (0-200%, default 50): angular falloff bias of the side stroke.</param>
/// <param name="WallpaperOffsetX">Manual wallpaper alignment offset in DIPs.</param>
/// <param name="WallpaperOffsetY">Manual wallpaper alignment offset in DIPs.</param>
/// <param name="LiveSampling">Continuously sample the desktop; false freezes the latest frame.</param>
/// <param name="LiveSamplingInterval">Target interval in milliseconds; frames are dropped under load.</param>
/// <param name="BackdropClarity">背景采样精度: backdrop sampling scale percentage (100 = native pixels).</param>
/// <param name="RefractionStrength">折射强度 (0-200%, default 100): scales inner and outer lens displacement.</param>
/// <param name="LensHeight">折射边缘宽度 (40-200%, default 100): scales inner and outer lens bezel height.</param>
/// <param name="ChromaticDispersion">棱镜色散 (0-200%, default 0): RGB chromatic aberration along the refracted ray.</param>
/// <param name="EdgeBlurScale">折射边缘柔化 (0-200%, default 100): scales the edge refraction blur radius.</param>
public record LiquidGlassSettings(
    double Clarity = 72,
    double FaceOpacity = 100,
    double FaceGain = 100,
    double FaceFill = 100,
    double RimScale = 120,
    double HighlightScale = 30,
    double RingScale = 46,
    double EdgeBias = 25,
    double ArcSpread = 50,
    double WallpaperOffsetX = 0,
    double WallpaperOffsetY = 0,
    bool LiveSampling = false,
    int LiveSamplingInterval = 10,
    double BackdropClarity = 50,
    double RefractionStrength = 100,
    double LensHeight = 100,
    double ChromaticDispersion = 0,
    double EdgeBlurScale = 100) : IRenderedGlassSettings
{
    // ---- fixed optical geometry (DIPs), shared with the shader and CPU twin ----

    /// <summary>Native capture scale of the glass pipeline (backdrop is sampled at half resolution by default).</summary>
    public const double CaptureScale = 0.5;

    /// <summary>Extent of the captured neighbourhood around the glass, in DIPs.</summary>
    public const double ExtentDips = 50.0;

    /// <summary>Inner lens height, in DIPs.</summary>
    public const double InnerLensHeightDips = 12.5;

    /// <summary>Inner lens peak displacement at the silhouette, in DIPs (pulled inward).</summary>
    public const double InnerLensAmountDips = 25.0;

    /// <summary>Outer lens height, in DIPs.</summary>
    public const double OuterLensHeightDips = 16.0;

    /// <summary>Outer lens peak displacement at the silhouette, in DIPs (pulled outward).</summary>
    public const double OuterLensAmountDips = 16.0;

    /// <summary>Outer lens weight over the last DIP before the silhouette.</summary>
    public const double OuterLensOpacity = 0.6;

    /// <summary>Blur radius of the fill layer, in DIPs.</summary>
    public const double FillBlurDips = 8.0;

    /// <summary>Blur radius of the edge refraction ray, in DIPs.</summary>
    public const double EdgeBlurDips = 5.0;

    /// <summary>Downward shift of the ring-shadow silhouette, in DIPs.</summary>
    public const double RingOffsetDips = 8.0;

    /// <summary>Ring-shadow Gaussian band width, in DIPs.</summary>
    public const double RingWidthDips = 5.0;

    /// <summary>Ring-shadow inner band width, in DIPs.</summary>
    public const double RingBandDips = 4.0;

    /// <summary>Center weight of the 13-tap mip downsample kernel.</summary>
    public const double MipCenterWeight = 0.10546875;

    /// <summary>Axis-neighbour weight of the 13-tap mip downsample kernel.</summary>
    public const double MipInnerWeight = 0.0902099609375;

    /// <summary>Diagonal weight of the 13-tap mip downsample kernel.</summary>
    public const double MipDiagonalWeight = 0.07708740234375;

    /// <summary>Outer-axis weight of the 13-tap mip downsample kernel.</summary>
    public const double MipOuterWeight = 0.05633544921875;

    /// <summary>Light angle for the regular (light) appearance, in radians (106°).</summary>
    public const double RegularLightAngle = 1.8500490071139892;

    /// <summary>Light angle for the dark appearance, in radians (75°).</summary>
    public const double DarkLightAngle = 1.3089969389957472;

    /// <summary>Maximum number of mip levels kept in the shared backdrop atlas (level 0..6).</summary>
    public const int AtlasLevels = 7;

    /// <summary>Default 通透度.</summary>
    public const double DefaultClarity = 72.0;

    /// <summary>Default 面层亮度 (%).</summary>
    public const double DefaultFaceGain = 100.0;

    /// <summary>Default 面层填充 (%).</summary>
    public const double DefaultFaceFill = 100.0;

    /// <summary>Default 镜面亮边 (%).</summary>
    public const double DefaultRimScale = 120.0;

    /// <summary>Default 高光强度 (%).</summary>
    public const double DefaultHighlightScale = 30.0;

    /// <summary>Default 环形弥散 (%).</summary>
    public const double DefaultRingScale = 46.0;

    /// <summary>Default 边缘暗弧 (%).</summary>
    public const double DefaultEdgeBias = 25.0;

    /// <summary>Default 暗弧扩散 (%).</summary>
    public const double DefaultArcSpread = 50.0;

    /// <summary>Convert the DIP constants into render pixels for a given DPI scale.</summary>
    public const double HighlightReference = 100.0;

    /// <summary>Slowest live sampling rate: 1 fps.</summary>
    public const int MaxLiveSamplingInterval = 1000;

    /// <summary>Fastest live sampling rate: ~100 fps.</summary>
    public const int MinLiveSamplingInterval = 10;

    /// <summary>Default live sampling interval: 10 ms.</summary>
    public const int DefaultLiveSamplingInterval = 10;

    /// <summary>Default live sampling state (false = static wallpaper mode).</summary>
    public const bool DefaultLiveSampling = false;

    /// <summary>Lowest 背景采样精度 (%).</summary>
    public const double MinBackdropClarity = 5.0;

    /// <summary>Default 背景采样精度 (%): the native half-resolution capture.</summary>
    public const double DefaultBackdropClarity = 50.0;

    /// <summary>Manual wallpaper alignment limit (DIPs).</summary>
    public const double WallpaperOffsetLimit = 200.0;

    /// <summary>Capture padding beyond the glass, in DIPs, covering the outer lens, mip blur and ring.</summary>
    public const double SamplingMarginDips = 48.0;

    /// <summary>Keep imported or hand-edited values finite and within the UI ranges.</summary>
    public LiquidGlassSettings Normalize() => this with
    {
        Clarity = Clamp(Clarity, 0, 100, DefaultClarity),
        FaceOpacity = Clamp(FaceOpacity, 0, 100, 100),
        FaceGain = Clamp(FaceGain, 0, 200, DefaultFaceGain),
        FaceFill = Clamp(FaceFill, 0, 200, DefaultFaceFill),
        RimScale = Clamp(RimScale, 0, 200, DefaultRimScale),
        HighlightScale = Clamp(HighlightScale, 0, 200, DefaultHighlightScale),
        RingScale = Clamp(RingScale, 0, 200, DefaultRingScale),
        EdgeBias = Clamp(EdgeBias, 0, 200, DefaultEdgeBias),
        ArcSpread = Clamp(ArcSpread, 0, 200, DefaultArcSpread),
        WallpaperOffsetX = Clamp(WallpaperOffsetX, -WallpaperOffsetLimit, WallpaperOffsetLimit, 0),
        WallpaperOffsetY = Clamp(WallpaperOffsetY, -WallpaperOffsetLimit, WallpaperOffsetLimit, 0),
        LiveSamplingInterval = Math.Clamp(LiveSamplingInterval, MinLiveSamplingInterval, MaxLiveSamplingInterval),
        BackdropClarity = Clamp(BackdropClarity, MinBackdropClarity, 100, DefaultBackdropClarity),
        RefractionStrength = Clamp(RefractionStrength, 0, 200, 100),
        LensHeight = Clamp(LensHeight, 40, 200, 100),
        ChromaticDispersion = Clamp(ChromaticDispersion, 0, 200, 0),
        EdgeBlurScale = Clamp(EdgeBlurScale, 0, 200, 100)
    };

    /// <summary>
    /// Compatibility view for auxiliary surfaces (the frameless clock's glyph renderer and the
    /// non-glass material rim overlay) that read the shared highlight/optics values. The card
    /// material itself no longer uses the retired Kyant-style parameter set.
    /// </summary>
    public double Highlight => Math.Clamp(HighlightScale * 2.0, 0.0, 100.0);

    /// <summary>Compatibility light direction for non-glass rim overlays (270° = top in screen coordinates).</summary>
    public double HighlightAngle => 270.0;

    /// <summary>Compatibility blur strength for the glyph renderer.</summary>
    public double Blur => 50.0;

    /// <summary>Compatibility refraction strength for the glyph renderer.</summary>
    public double Refraction => RefractionStrength;

    /// <summary>Compatibility vibrancy for the glyph renderer.</summary>
    public double Vibrancy => 33.0;

    /// <summary>Compatibility dispersion for the glyph renderer.</summary>
    public double Dispersion => ChromaticDispersion > 0 ? ChromaticDispersion : 30.0;

    /// <summary>Clarity in 0..1.</summary>
    public double Clarity01 => Clarity / 100.0;

    /// <summary>Face opacity in 0..1 (values above 100% saturate).</summary>
    public double FaceOpacity01 => Math.Clamp(FaceOpacity / 100.0, 0.0, 1.0);

    /// <summary>Face brightness multiplier (1 = baseline).</summary>
    public double FaceGainScale => FaceGain / 100.0;

    /// <summary>Face fill veil multiplier (1 = baseline).</summary>
    public double FaceFillScale => FaceFill / 100.0;

    /// <summary>Highlight rim scale (1 = baseline; native default 1.2).</summary>
    public double RimScale01 => RimScale / 100.0;

    /// <summary>Top/bottom highlight mask scale (native default 0.3 → mask cap 0.51).</summary>
    public double HighlightScale01 => HighlightScale / 100.0;

    /// <summary>Ring-shadow scale (native default 0.46 → ring coefficient 0.046).</summary>
    public double RingScale01 => RingScale / 100.0;

    /// <summary>Side dark-arc bias (native default 0.25 → color bias -0.3).</summary>
    public double EdgeBias01 => EdgeBias / 100.0;

    /// <summary>Side stroke angular bias (native default 0.5).</summary>
    public double ArcSpread01 => ArcSpread / 100.0;

    /// <summary>Refraction displacement multiplier (1.0 = baseline).</summary>
    public double RefractionStrength01 => RefractionStrength / 100.0;

    /// <summary>Lens bevel height/width multiplier (1.0 = baseline).</summary>
    public double LensHeight01 => LensHeight / 100.0;

    /// <summary>Chromatic dispersion strength (0.0 = off, 1.0 = standard prism, 2.0 = intense).</summary>
    public double ChromaticDispersion01 => ChromaticDispersion / 100.0;

    /// <summary>Edge refraction blur multiplier (1.0 = baseline).</summary>
    public double EdgeBlurScale01 => EdgeBlurScale / 100.0;

    /// <summary>The light angle in radians used by the side stroke's key/fill threshold.</summary>
    public double LightAngleRadians(bool dark) => dark ? DarkLightAngle : RegularLightAngle;

    /// <summary>Clarity-driven fill weights and face recipe.</summary>
    public HyperGlassRecipe Recipe(bool dark) => HyperGlassRecipe.Create(this, dark);

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>
/// The clarity/face recipe shared by the GPU shader uniforms and the CPU twin. All colours are
/// straight (un-premultiplied) RGB in 0..1.
/// </summary>
public readonly record struct HyperGlassRecipe(
    float FillMinWeight,
    float FillMaxWeight,
    float FillMixWeight,
    float FaceSaturation,
    float FaceBrightness,
    float FaceContrast,
    float FaceFillAlpha,
    float FaceFillR,
    float FaceFillG,
    float FaceFillB,
    float LuminanceRollOff,
    float MaterialOpacity,
    float KeyThreshold)
{
    /// <summary>Default light-mode mask veil alpha (gentle subtle dimming for airy light glass contrast).</summary>
    public const float LightMaskVeilBase = 0.11f;

    /// <summary>Default dark-mode mask veil alpha (smoky dark translucent glass matching macOS 26/27).</summary>
    public const float DarkMaskVeilBase = 0.26f;

    /// <summary>Builds the light or dark clarity/face recipe from normalized liquid-glass settings.</summary>
    public static HyperGlassRecipe Create(LiquidGlassSettings s, bool dark)
    {
        var blurAdjustment = (s.Clarity - 50.0) / 50.0;

        // Fill weights: strong smoky darken in dark mode, gentle subtle darken in light mode
        // so light glass has refined depth and crisp white-text contrast without feeling heavy.
        var w0 = dark ? 0.9f : 0.28f;
        var w1 = 0.0f;
        var w2 = 0.5f;

        if (blurAdjustment < 0.0)
        {
            var clear = (float)Math.Min(-blurAdjustment, 1.0);
            var lower = 1.0f - clear;
            var minMaxScale = 0.75f + 0.25f * lower;
            w0 *= minMaxScale;
            w1 *= minMaxScale;
            w2 *= lower;
        }
        else if (blurAdjustment > 0.0)
        {
            var frosted = (float)Math.Min(blurAdjustment, 1.0);
            w2 = 0.5f + 0.5f * frosted;
        }

        // Face colour grade: light mode applies mild luminance roll-off to tame bright wallpaper hotspots;
        // dark mode applies stronger luminance roll-off for a composed smoky backdrop.
        var face = new[]
        {
            dark ? 1.25f : 1.16f,
            (dark ? 0.10f : 0.03f) * (float)s.FaceGainScale,
            dark ? 1.12f : 1.05f
        };
        var rollOff = dark ? 0.42f : 0.18f;

        // Mask veil: gentle cool-dark dimming veil in light mode (clearly airier than dark mode's smoky charcoal veil).
        float[] faceFill = dark ? [0.09f, 0.09f, 0.11f] : [0.12f, 0.13f, 0.16f];
        var baseVeil = dark ? DarkMaskVeilBase : LightMaskVeilBase;
        var faceFillAlpha = Math.Clamp(baseVeil * (float)s.FaceFillScale, 0.0f, 1.0f);

        var angle = s.LightAngleRadians(dark);
        return new HyperGlassRecipe(
            FillMinWeight: w0,
            FillMaxWeight: w1,
            FillMixWeight: w2,
            FaceSaturation: face[0],
            FaceBrightness: face[1],
            FaceContrast: face[2],
            FaceFillAlpha: faceFillAlpha,
            FaceFillR: faceFill[0],
            FaceFillG: faceFill[1],
            FaceFillB: faceFill[2],
            LuminanceRollOff: rollOff,
            MaterialOpacity: (float)s.FaceOpacity01,
            KeyThreshold: (float)Math.Cos(angle));
    }
}
