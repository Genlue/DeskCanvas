namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// Application theme settings (unified macOS-aligned model).
/// <para>
/// Acrylic has been removed. Widget appearance is driven by <see cref="WidgetStyle"/>,
/// <see cref="DimWidgets"/>, and system Light/Dark mode (<see cref="DarkMode"/> / <see cref="AutoTheme"/>).
/// <see cref="AccentColor"/> affects only non-widget host UI (e.g. GlassDesign settings window),
/// never desktop widgets.
/// </para>
/// </summary>
public record Theme(
    bool? DarkMode,
    string? AccentColor,
    double OpacityLevel,
    bool Monochrome,
    bool UseNativeFrame,
    string FontFamily,
    SurfaceStyle? Surface = null,
    string? SolidBackgroundDark = null,
    string? SolidBackgroundLight = null,
    MonochromeStyle? MonochromeVariant = null,
    bool AutoTheme = false,
    LiquidGlassSettings? LiquidGlass = null,
    bool TextShadowEnabled = false,
    double TextShadowStrength = 50,
    double AccentShift = 0,
    bool FollowAccentBackground = false,
    WidgetStyle? WidgetStyle = null,
    DimWidgetsMode? DimWidgets = null,
    TintSettings? Tint = null,
    double FullColorHighlight = 100)
{
    /// <summary>Default card background in dark mode (macOS dark card).</summary>
    public const string DefaultSolidBackgroundDark = "#1C1C1E";

    /// <summary>Default card background in light mode (macOS light card).</summary>
    public const string DefaultSolidBackgroundLight = "#FFFFFF";

    /// <summary>Monochrome ink for Liquid Glass / Dimmed widgets is strictly Black/White.</summary>
    public const MonochromeStyle DefaultMonochromeVariant = MonochromeStyle.BlackWhite;

    /// <summary>
    /// Effective macOS-aligned widget style. If <see cref="WidgetStyle"/> is unset, derives cleanly
    /// from <see cref="Surface"/> (LiquidGlass → Clear, Tinted → Tinted, otherwise FullColor).
    /// </summary>
    public WidgetStyle EffectiveWidgetStyle => WidgetStyle ?? Surface switch
    {
        SurfaceStyle.LiquidGlass => Settings.WidgetStyle.Clear,
        SurfaceStyle.Tinted => Settings.WidgetStyle.Tinted,
        _ => Settings.WidgetStyle.FullColor,
    };

    /// <summary>Effective macOS "Dim widgets on desktop" mode (defaults to Automatically).</summary>
    public DimWidgetsMode EffectiveDimWidgets => DimWidgets ?? DimWidgetsMode.Automatically;

    /// <summary>Effective reserved Tinted interface settings.</summary>
    public TintSettings EffectiveTint => (Tint ?? new TintSettings()).Normalize();

    /// <summary>Independent FullColor top/bottom edge glow strength (0–200%, default 100% = 1.0× reference).</summary>
    public double EffectiveFullColorHighlight => double.IsFinite(FullColorHighlight) ? Math.Clamp(FullColorHighlight, 0.0, 200.0) : 100.0;

    /// <summary>
    /// The effective surface material. Legacy invalid values (such as removed Acrylic = 0)
    /// normalize cleanly to <see cref="SurfaceStyle.FullColor"/>.
    /// </summary>
    public SurfaceStyle EffectiveSurface => Surface switch
    {
        SurfaceStyle.LiquidGlass => SurfaceStyle.LiquidGlass,
        SurfaceStyle.FullColor => SurfaceStyle.FullColor,
        SurfaceStyle.Tinted => SurfaceStyle.Tinted,
        _ => EffectiveWidgetStyle switch
        {
            Settings.WidgetStyle.Clear => SurfaceStyle.LiquidGlass,
            Settings.WidgetStyle.Tinted => SurfaceStyle.Tinted,
            _ => SurfaceStyle.FullColor,
        },
    };

    /// <summary>True for translucent refractive glass surfaces (LiquidGlass or Tinted).</summary>
    public bool IsGlass => EffectiveSurface is SurfaceStyle.LiquidGlass or SurfaceStyle.Tinted;

    /// <summary>Static refractive wallpaper material (LiquidGlass or Tinted glass pipeline).</summary>
    public bool IsLiquidGlass => EffectiveSurface is SurfaceStyle.LiquidGlass or SurfaceStyle.Tinted;

    /// <summary>True when the reserved Tinted surface mode is selected.</summary>
    public bool IsTinted => EffectiveSurface == SurfaceStyle.Tinted;

    /// <summary>SoftGlow legacy flag, always false.</summary>
    public bool IsSoftGlow => false;

    /// <summary>True for wallpaper-sampled glass materials.</summary>
    public bool UsesRenderedGlass => EffectiveSurface is SurfaceStyle.LiquidGlass or SurfaceStyle.Tinted;

    /// <summary>Acrylic / native OS blur has been completely removed.</summary>
    public bool UsesNativeBlur => false;

    /// <summary>True for the 全彩 / FullColor surface.</summary>
    public bool IsFullColor => EffectiveSurface == SurfaceStyle.FullColor;

    /// <summary>Alias for IsFullColor.</summary>
    public bool IsColorful => IsFullColor;

    /// <summary>Defaults and validated ranges of the liquid glass optics.</summary>
    public LiquidGlassSettings EffectiveLiquidGlass =>
        (LiquidGlass ?? new LiquidGlassSettings()).Normalize();

    /// <summary>The sampling-pipeline settings of the active wallpaper-sampled material.</summary>
    public IRenderedGlassSettings EffectiveGlass => EffectiveLiquidGlass;

    /// <summary>Normalize material, stripping removed Acrylic values.</summary>
    public Theme NormalizeMaterial() => this with
    {
        Surface = EffectiveSurface,
        WidgetStyle = EffectiveWidgetStyle,
        DimWidgets = EffectiveDimWidgets,
        Tint = EffectiveTint,
    };

    /// <summary>
    /// Normalizes theme settings for its effective surface material.
    /// <see cref="AccentColor"/> is preserved strictly for non-widget host UI; widget monochrome
    /// and surface properties are locked to the macOS appearance contract.
    /// </summary>
    public Theme NormalizeForSurface()
    {
        var theme = NormalizeMaterial() with
        {
            AccentShift = 0,
            FollowAccentBackground = false,
            UseNativeFrame = false,
        };

        return theme.EffectiveSurface switch
        {
            SurfaceStyle.FullColor => theme with
            {
                Monochrome = false,
                MonochromeVariant = null,
                OpacityLevel = 1.0,
            },
            SurfaceStyle.Tinted => theme with
            {
                Monochrome = true,
                MonochromeVariant = MonochromeStyle.BlackWhite,
                OpacityLevel = double.IsFinite(theme.OpacityLevel) ? Math.Clamp(theme.OpacityLevel, 0.08, 0.65) : 0.22,
            },
            _ => theme with
            {
                Monochrome = true,
                MonochromeVariant = MonochromeStyle.BlackWhite,
                OpacityLevel = double.IsFinite(theme.OpacityLevel) ? Math.Clamp(theme.OpacityLevel, 0.08, 0.65) : 0.20,
            },
        };
    }

    /// <summary>Effective dark-mode solid background hex.</summary>
    public string EffectiveSolidBackgroundDark => SolidBackgroundDark ?? DefaultSolidBackgroundDark;

    /// <summary>Effective light-mode solid background hex.</summary>
    public string EffectiveSolidBackgroundLight => SolidBackgroundLight ?? DefaultSolidBackgroundLight;

    /// <summary>Effective monochrome variant (strictly BlackWhite under macOS alignment).</summary>
    public MonochromeStyle EffectiveMonochromeVariant => MonochromeStyle.BlackWhite;

    /// <summary>Normalized text shadow strength in the range [0, 1].</summary>
    public double EffectiveTextShadowStrength => Math.Clamp(TextShadowStrength, 0, 100) / 100.0;

    /// <summary>Legacy accent shift (always 0 since widget accent color is removed).</summary>
    public double EffectiveAccentShift => 0;
}
