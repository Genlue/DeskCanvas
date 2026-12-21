using Avalonia.Media;
using Avalonia.Styling;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services;

/// <summary>
/// Immutable, resolved widget theme profile produced by <see cref="ThemeProfileResolver"/>
/// from the unified macOS appearance matrix.
/// </summary>
public sealed record ResolvedThemeProfile(
    Theme Theme,
    ThemeVariant Variant,
    SurfaceStyle Surface,
    ThemeColorPolicy ColorPolicy,
    MonochromeStyle? MonochromeVariant,
    Color? AccentColor,
    string ScopeSignature,
    WidgetStyle WidgetStyle = WidgetStyle.FullColor,
    DimWidgetsMode DimMode = DimWidgetsMode.Automatically,
    bool IsDimmed = false,
    double WidgetTextOpacity = 1.0,
    string? TintColorHex = null,
    double TintStrength = 0.0);
