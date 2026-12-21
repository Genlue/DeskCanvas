using Avalonia.Media;
using Avalonia.Styling;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services;

/// <summary>
/// Pure resolver that derives an immutable <see cref="ResolvedThemeProfile"/> from a raw theme,
/// theme variant, and desktop focus state using the unified macOS appearance matrix.
/// <para>
/// Widgets never consume <see cref="Theme.AccentColor"/>: FullColor renders native palettes,
/// Clear / Dimmed renders pure black/white monochrome ink, and Tinted exposes reserved tint tokens.
/// </para>
/// </summary>
public static class ThemeProfileResolver
{
    public static ResolvedThemeProfile Resolve(
        Theme rawTheme,
        ThemeVariant variant,
        AppSettings? settings = null,
        bool isDesktopFocused = true)
    {
        var theme = rawTheme.NormalizeForSurface();
        var isDark = variant == ThemeVariant.Dark;

        var mac = MacOsAppearanceResolver.Resolve(
            widgetStyle: theme.EffectiveWidgetStyle,
            dimMode: theme.EffectiveDimWidgets,
            isDesktopFocused: isDesktopFocused,
            isDark: isDark,
            tint: theme.EffectiveTint);

        var resolvedTheme = theme with
        {
            Surface = mac.EffectiveSurface,
            OpacityLevel = mac.BackgroundOpacity,
            Monochrome = mac.ColorPolicy != ThemeColorPolicy.ColorfulFixed,
            MonochromeVariant = mac.ColorPolicy == ThemeColorPolicy.ColorfulFixed
                ? null
                : MonochromeStyle.BlackWhite,
        };

        var monochromeVariant = mac.ColorPolicy == ThemeColorPolicy.ColorfulFixed
            ? (MonochromeStyle?)null
            : MonochromeStyle.BlackWhite;

        var scopeSignature =
            $"{mac.ColorPolicy}:{variant.Key}:{mac.EffectiveSurface}:style={mac.WidgetStyle}:dim={mac.IsDimmed}:tint={mac.TintColorHex ?? "auto"}:str={mac.TintStrength:F2}:rev3";

        return new ResolvedThemeProfile(
            Theme: resolvedTheme,
            Variant: variant,
            Surface: mac.EffectiveSurface,
            ColorPolicy: mac.ColorPolicy,
            MonochromeVariant: monochromeVariant,
            AccentColor: null, // Accent color is strictly host/settings-only; never applied to widgets.
            ScopeSignature: scopeSignature,
            WidgetStyle: mac.WidgetStyle,
            DimMode: mac.DimMode,
            IsDimmed: mac.IsDimmed,
            WidgetTextOpacity: mac.WidgetTextOpacity,
            TintColorHex: mac.TintColorHex,
            TintStrength: mac.TintStrength);
    }
}
