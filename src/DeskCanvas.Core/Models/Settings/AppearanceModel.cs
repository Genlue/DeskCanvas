namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// Unified macOS-aligned widget visual style (System Settings → Appearance / Desktop &amp; Dock).
/// Replaces the legacy split between separate Acrylic, Solid, and Liquid Glass themes.
/// </summary>
public enum WidgetStyle
{
    /// <summary>全彩 (macOS Default): native full-color widgets that dim into desaturated monochrome when dimmed.</summary>
    FullColor = 0,

    /// <summary>液态玻璃 (macOS Clear): refractive liquid glass with pure black/white monochrome ink.</summary>
    Clear = 1,

    /// <summary>色调 (macOS Tinted): reserved unified tint interface for future uniform tinting across all widgets.</summary>
    Tinted = 2,
}

/// <summary>
/// macOS Desktop &amp; Dock → "Dim widgets on desktop" behavior.
/// Controls when desktop widgets transition between active and dimmed appearance.
/// </summary>
public enum DimWidgetsMode
{
    /// <summary>自动 (macOS Automatically): active when desktop is focused; dimmed when an application window is active.</summary>
    Automatically = 0,

    /// <summary>始终 (macOS Always): widgets remain dimmed/monochrome even when the desktop is focused.</summary>
    Always = 1,

    /// <summary>从不 (macOS Never): widgets remain active/full-color regardless of desktop focus.</summary>
    Never = 2,
}

/// <summary>
/// Reserved unified Tinted (色调) configuration contract.
/// Kept as a clean, central interface so uniform tinting can be rolled out to all widgets
/// from a single point without breaking persisted settings or resolver signatures.
/// </summary>
public sealed record TintSettings(
    string? ColorHex = null,
    double Strength = 0.35,
    bool Enabled = false)
{
    /// <summary>Default tint overlay strength (0..1).</summary>
    public const double DefaultStrength = 0.35;

    /// <summary>Returns a clamped, trimmed copy of the tint settings.</summary>
    public TintSettings Normalize() => this with
    {
        ColorHex = string.IsNullOrWhiteSpace(ColorHex) ? null : ColorHex.Trim(),
        Strength = double.IsFinite(Strength) ? Math.Clamp(Strength, 0.0, 1.0) : DefaultStrength,
    };
}

/// <summary>
/// Pure, immutable output of the strict macOS widget appearance matrix:
/// (WidgetStyle × DimWidgetsMode × DesktopFocus × SystemLight/Dark).
/// </summary>
public sealed record ResolvedMacOsWidgetAppearance(
    WidgetStyle WidgetStyle,
    DimWidgetsMode DimMode,
    bool IsDesktopFocused,
    bool IsDark,
    bool IsDimmed,
    SurfaceStyle EffectiveSurface,
    ThemeColorPolicy ColorPolicy,
    double WidgetTextOpacity,
    double BackgroundOpacity,
    string CardBackgroundLight,
    string CardBackgroundDark,
    string? TintColorHex,
    double TintStrength);

/// <summary>
/// Single source of truth for the strict macOS relationship between:
/// system Light/Dark appearance, WidgetStyle (FullColor / Clear / Tinted),
/// DimWidgetsMode (Automatically / Always / Never), and desktop focus state.
/// </summary>
public static class MacOsAppearanceResolver
{
    /// <summary>Active FullColor light card surface hex.</summary>
    public const string ActiveCardLight = "#FFFFFF";
    /// <summary>Active FullColor dark card surface hex.</summary>
    public const string ActiveCardDark = "#1C1C1E";
    /// <summary>Dimmed light card surface hex.</summary>
    public const string DimmedCardLight = "#F2F2F7";
    /// <summary>Dimmed dark card surface hex.</summary>
    public const string DimmedCardDark = "#2C2C2E";

    /// <summary>Computes whether desktop widgets should currently be dimmed.</summary>
    public static bool ComputeIsDimmed(DimWidgetsMode dimMode, bool isDesktopFocused) => dimMode switch
    {
        DimWidgetsMode.Always => true,
        DimWidgetsMode.Never => false,
        _ => !isDesktopFocused,
    };

    /// <summary>Resolves the effective macOS widget appearance from style, dim mode, focus, and system theme.</summary>
    public static ResolvedMacOsWidgetAppearance Resolve(
        WidgetStyle widgetStyle,
        DimWidgetsMode dimMode,
        bool isDesktopFocused,
        bool isDark,
        TintSettings? tint = null)
    {
        var isDimmed = ComputeIsDimmed(dimMode, isDesktopFocused);
        var normalizedTint = (tint ?? new TintSettings()).Normalize();

        return widgetStyle switch
        {
            // Clear: crisp bright monochrome liquid glass when active; softer dimmed glass when backgrounded.
            WidgetStyle.Clear => new ResolvedMacOsWidgetAppearance(
                WidgetStyle: WidgetStyle.Clear,
                DimMode: dimMode,
                IsDesktopFocused: isDesktopFocused,
                IsDark: isDark,
                IsDimmed: isDimmed,
                EffectiveSurface: SurfaceStyle.LiquidGlass,
                ColorPolicy: ThemeColorPolicy.MonochromeBlackWhite,
                WidgetTextOpacity: isDimmed ? 0.62 : 1.0,
                BackgroundOpacity: isDimmed ? 0.14 : 0.22,
                CardBackgroundLight: DimmedCardLight,
                CardBackgroundDark: DimmedCardDark,
                TintColorHex: null,
                TintStrength: 0.0),

            // Tinted: unified wallpaper/custom tinted glass; dims contrast & tint saturation when backgrounded.
            WidgetStyle.Tinted => new ResolvedMacOsWidgetAppearance(
                WidgetStyle: WidgetStyle.Tinted,
                DimMode: dimMode,
                IsDesktopFocused: isDesktopFocused,
                IsDark: isDark,
                IsDimmed: isDimmed,
                EffectiveSurface: SurfaceStyle.Tinted,
                ColorPolicy: ThemeColorPolicy.TintedReserved,
                WidgetTextOpacity: isDimmed ? 0.66 : 1.0,
                BackgroundOpacity: isDimmed ? 0.15 : 0.22,
                CardBackgroundLight: DimmedCardLight,
                CardBackgroundDark: DimmedCardDark,
                TintColorHex: normalizedTint.ColorHex,
                TintStrength: isDimmed ? normalizedTint.Strength * 0.55 : normalizedTint.Strength),

            // FullColor (macOS Default):
            // Active → vibrant full-color opaque cards; Dimmed → receded low-contrast monochrome glass.
            _ => isDimmed
                ? new ResolvedMacOsWidgetAppearance(
                    WidgetStyle: WidgetStyle.FullColor,
                    DimMode: dimMode,
                    IsDesktopFocused: isDesktopFocused,
                    IsDark: isDark,
                    IsDimmed: true,
                    EffectiveSurface: SurfaceStyle.LiquidGlass,
                    ColorPolicy: ThemeColorPolicy.MonochromeBlackWhite,
                    WidgetTextOpacity: 0.65,
                    BackgroundOpacity: 0.15,
                    CardBackgroundLight: DimmedCardLight,
                    CardBackgroundDark: DimmedCardDark,
                    TintColorHex: null,
                    TintStrength: 0.0)
                : new ResolvedMacOsWidgetAppearance(
                    WidgetStyle: WidgetStyle.FullColor,
                    DimMode: dimMode,
                    IsDesktopFocused: isDesktopFocused,
                    IsDark: isDark,
                    IsDimmed: false,
                    EffectiveSurface: SurfaceStyle.FullColor,
                    ColorPolicy: ThemeColorPolicy.ColorfulFixed,
                    WidgetTextOpacity: 1.0,
                    BackgroundOpacity: 1.0,
                    CardBackgroundLight: ActiveCardLight,
                    CardBackgroundDark: ActiveCardDark,
                    TintColorHex: null,
                    TintStrength: 0.0),
        };
    }
}
