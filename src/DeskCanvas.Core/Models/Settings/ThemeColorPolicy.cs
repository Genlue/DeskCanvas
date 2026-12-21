namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// Dictates how widget foreground and semantic colors are resolved.
/// <para>
/// Widgets no longer have a user-configurable accent color: FullColor renders native
/// multi-color palettes, Clear / Dimmed renders pure black/white monochrome ink, and
/// Tinted reserves a unified tinting hook. <see cref="Theme.AccentColor"/> only applies
/// to non-widget host UI (such as the GlassDesign settings shell).
/// </para>
/// </summary>
public enum ThemeColorPolicy
{
    /// <summary>
    /// Fixed multi-color palette used by active FullColor widgets.
    /// User accent color and monochrome overrides are strictly ignored.
    /// </summary>
    ColorfulFixed = 0,

    /// <summary>
    /// Pure achromatic black/white policy used by Liquid Glass (Clear) and dimmed widgets:
    /// pure black ink in Light mode, pure white ink in Dark mode, with zero widget accent color.
    /// </summary>
    MonochromeBlackWhite = 1,

    /// <summary>
    /// Reserved unified Tinted policy interface. Currently renders via monochrome-compatible
    /// clear glass while exposing uniform tint color/strength tokens for future rollout.
    /// </summary>
    TintedReserved = 2,
}
