namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// Built-in macOS-aligned widget appearance presets (Acrylic removed).
/// </summary>
public static class ThemePresets
{
    /// <summary>Built-in widget surface presets (FullColor and Clear/LiquidGlass).</summary>
    public static readonly Theme[] SurfaceTemplates =
    [
        new(
            DarkMode: null,
            AccentColor: null,
            OpacityLevel: 1.0,
            Monochrome: false,
            UseNativeFrame: false,
            FontFamily: "Microsoft YaHei UI",
            Surface: SurfaceStyle.FullColor,
            WidgetStyle: WidgetStyle.FullColor,
            DimWidgets: DimWidgetsMode.Automatically),
        new(
            DarkMode: null,
            AccentColor: null,
            OpacityLevel: 0.20,
            Monochrome: true,
            UseNativeFrame: false,
            FontFamily: "Microsoft YaHei UI",
            Surface: SurfaceStyle.LiquidGlass,
            MonochromeVariant: MonochromeStyle.BlackWhite,
            LiquidGlass: new LiquidGlassSettings(),
            WidgetStyle: WidgetStyle.Clear,
            DimWidgets: DimWidgetsMode.Automatically),
    ];
}
