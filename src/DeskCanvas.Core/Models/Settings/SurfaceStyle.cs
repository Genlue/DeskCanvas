namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// The resolved widget surface material.
/// <para>
/// Acrylic has been removed completely. Widgets use a unified macOS-aligned model:
/// FullColor (default vibrant cards), LiquidGlass (clear refractive glass with pure
/// black/white ink), and Tinted (reserved uniform tinting interface).
/// </para>
/// </summary>
public enum SurfaceStyle
{
    /// <summary>液态玻璃 (Liquid Glass / macOS Clear): refractive wallpaper glass with pure black/white monochrome ink.</summary>
    LiquidGlass = 2,

    /// <summary>全彩 (Full Color / macOS Default): rich multi-color widget surfaces adapting to Light/Dark mode.</summary>
    FullColor = 4,

    /// <summary>色调 (Tinted / macOS Tinted): reserved unified tinted surface interface for future uniform tinting.</summary>
    Tinted = 6,

    /// <summary>多彩 (Colorful) alias for FullColor.</summary>
    Colorful = FullColor
}
