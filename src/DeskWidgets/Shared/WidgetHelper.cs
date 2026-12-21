using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using DeskCanvas.Services;

namespace DeskWidgets.Helpers;

public enum VisualMode
{
    FullColor,
    ClearDimmed,
    Tinted,
}

public enum DiscreteSize
{
    Small2x2,
    Medium4x2,
    Large4x4,
    ExtraLargePortrait4x8,
}

internal static class WidgetHelper
{
    /// <summary>
    /// Apple SF Pro / PingFang SC fallback stack for Windows so CJK &amp; tabular digits
    /// match macOS 27 Golden Gate typography proportions and weights.
    /// </summary>
    public static readonly FontFamily AppleFont =
        new("SF Pro Display, SF Pro Text, PingFang SC, Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");

    public static VisualMode ResolveVisualMode(Control control)
    {
        var theme = PanelAppearanceResolver.ResolveEffectiveTheme(
            PanelAppearanceResolver.TryResolveSettingsProvider(),
            TopLevel.GetTopLevel(control) as Window);

        if (theme is { IsColorful: false, IsTinted: true })
            return VisualMode.Tinted;

        if (theme is { IsColorful: false, IsTinted: false })
            return VisualMode.ClearDimmed;

        return VisualMode.FullColor;
    }

    public static bool IsDarkMode(Control control) =>
        control.ActualThemeVariant == ThemeVariant.Dark;

    // macOS 26/27 HIG FullColor Light / Dark semantic palette
    public static Color FullColorCardBackground(bool isDark) =>
        isDark ? Color.Parse("#1C1C1E") : Colors.White;

    public static Color FullColorCardSurfaceElevated(bool isDark) =>
        isDark ? Color.Parse("#2C2C2E") : Color.Parse("#F2F2F7");

    public static Color FullColorPrimaryInk(bool isDark) =>
        isDark ? Color.Parse("#F5F5F7") : Color.Parse("#1C1C1E");

    public static Color FullColorSecondaryInk(bool isDark) =>
        isDark ? Color.Parse("#AEAEB2") : Color.Parse("#636366");

    public static Color FullColorTertiaryInk(bool isDark) =>
        isDark ? Color.Parse("#8E8E93") : Color.Parse("#8E8E93");

    public static Color FullColorDivider(bool isDark) =>
        isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);

    public static Color FullColorTrack(bool isDark) =>
        isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);

    public static Color FullColorAccentRed(bool isDark) =>
        isDark ? Color.Parse("#FF453A") : Color.Parse("#FF3B30");

    public static Color FullColorAccentOrange(bool isDark) =>
        isDark ? Color.Parse("#FF9F0A") : Color.Parse("#FF9500");

    public static Color FullColorAccentGreen(bool isDark) =>
        isDark ? Color.Parse("#30D158") : Color.Parse("#34C759");

    public static Color FullColorAccentBlue(bool isDark) =>
        isDark ? Color.Parse("#0A84FF") : Color.Parse("#007AFF");

    public static Color ResolveMonoColor(Control control, Color fallback)
    {
        return ThemeScopeResolver.ResolveColor(
            control,
            "SystemControlForegroundBaseHighBrush",
            control.ActualThemeVariant,
            fallback);
    }

    public enum TintRole
    {
        Primary,
        Secondary,
        Tertiary,
        Accent,
        OnAccent,
        Fill,
        FillStrong,
        Divider,
    }

    public static Color ResolveTintColor(Control control, Color fallback)
    {
        return ThemeScopeResolver.ResolveColor(
            control,
            "WidgetTintBrush",
            control.ActualThemeVariant,
            fallback);
    }

    public static Color ResolveTintRole(Control control, TintRole role, Color fallback)
    {
        var key = role switch
        {
            TintRole.Primary => "WidgetTintBrush",
            TintRole.Secondary => "WidgetTintSecondaryBrush",
            TintRole.Tertiary => "WidgetTintTertiaryBrush",
            TintRole.Accent => "WidgetTintAccentBrush",
            TintRole.OnAccent => "WidgetTintOnAccentBrush",
            TintRole.Fill => "WidgetTintFillBrush",
            TintRole.FillStrong => "WidgetTintFillStrongBrush",
            TintRole.Divider => "WidgetTintDividerBrush",
            _ => "WidgetTintBrush",
        };
        return ThemeScopeResolver.ResolveColor(control, key, control.ActualThemeVariant, fallback);
    }

    public static Color WithAlpha(Color color, double alpha)
    {
        var a = (byte)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
        return Color.FromArgb(a, color.R, color.G, color.B);
    }

    public static double ResolveCardCornerRadius(Control control, double fallback = 24.0)
    {
        var r = (TopLevel.GetTopLevel(control) as DeskCanvas.Views.Widget)?.Radius.TopLeft ?? 0;
        return r > 0 ? r : fallback;
    }

    /// <summary>
    /// Classifies the rendered card pixel bounds into one of the 4 discrete macOS widget sizes:
    /// Small (2×2), Medium (4×2), Large (4×4), ExtraLargePortrait (4×8).
    /// </summary>
    public static DiscreteSize ResolveDiscreteSize(double width, double height)
    {
        if (width <= 1 || height <= 1)
            return DiscreteSize.Small2x2;

        var aspect = width / height;
        if (aspect >= 1.45)
            return DiscreteSize.Medium4x2;

        if (aspect <= 0.72)
            return DiscreteSize.ExtraLargePortrait4x8;

        // Roughly square: distinguish 2×2 (~160-240 DIP) from 4×4 (~320-480 DIP).
        return Math.Max(width, height) >= 285.0
            ? DiscreteSize.Large4x4
            : DiscreteSize.Small2x2;
    }

    public static bool IsAllowedSpan(int columns, int rows, IReadOnlyList<(int Columns, int Rows)> allowed)
    {
        for (var i = 0; i < allowed.Count; i++)
        {
            if (allowed[i].Columns == columns && allowed[i].Rows == rows)
                return true;
        }
        return false;
    }

    public static (int Columns, int Rows) SnapSpan(int columns, int rows, IReadOnlyList<(int Columns, int Rows)> allowed)
    {
        if (allowed.Count == 0)
            return (2, 2);

        var best = allowed[0];
        var bestDist = int.MaxValue;
        for (var i = 0; i < allowed.Count; i++)
        {
            var (c, r) = allowed[i];
            var d = Math.Abs(c - columns) + Math.Abs(r - rows);
            if (d < bestDist)
            {
                bestDist = d;
                best = (c, r);
            }
        }
        return best;
    }

    public static DropShadowEffect SubtleTextShadow(double blur = 4.0, double offsetY = 1.0, byte alpha = 0x45) => new()
    {
        Color = Color.FromArgb(alpha, 0, 0, 0),
        BlurRadius = blur,
        OffsetX = 0,
        OffsetY = offsetY,
        Opacity = 1.0,
    };

    public static DropShadowEffect SubtleCardShadow(double blur = 12.0, double offsetY = 3.0, byte alpha = 0x26) => new()
    {
        Color = Color.FromArgb(alpha, 0, 0, 0),
        BlurRadius = blur,
        OffsetX = 0,
        OffsetY = offsetY,
        Opacity = 1.0,
    };

    /// <summary>
    /// Builds an Apple-style continuous-curvature squircle (G2 superellipse-like cubic Bézier contour)
    /// so rounded tiles have graceful, organic corner transitions rather than a circular arc meeting a flat edge.
    /// Automatically degrades to a smooth full capsule / circle when <paramref name="cornerRadius"/> reaches half the short side.
    /// </summary>
    public static StreamGeometry CreateContinuousSquircle(Rect rect, double cornerRadius, double smoothing = 0.60)
    {
        var g = new StreamGeometry();
        if (rect.Width <= 0.5 || rect.Height <= 0.5)
            return g;

        var maxR = Math.Min(rect.Width, rect.Height) * 0.5;
        var r = Math.Clamp(cornerRadius, 0.0, maxR);
        var x = rect.X;
        var y = rect.Y;
        var w = rect.Width;
        var h = rect.Height;

        using var ctx = g.Open();

        if (r <= 0.5)
        {
            ctx.BeginFigure(new Point(x, y), true);
            ctx.LineTo(new Point(x + w, y));
            ctx.LineTo(new Point(x + w, y + h));
            ctx.LineTo(new Point(x, y + h));
            ctx.EndFigure(true);
            return g;
        }

        // Apple continuous corner extension: ease tangent transition smoothly along each edge
        var s = Math.Clamp(smoothing, 0.0, 1.0);
        var extX = Math.Min(w * 0.5, r * (1.0 + 0.52 * s));
        var extY = Math.Min(h * 0.5, r * (1.0 + 0.52 * s));
        // Cubic Bézier handle ratio tuned for smooth G2-like transition from flat edge into corner
        const double k = 0.55228475;
        var cX = extX * (k + 0.14 * s);
        var cY = extY * (k + 0.14 * s);

        ctx.BeginFigure(new Point(x + extX, y), true);
        // Top edge -> Top-right continuous corner
        ctx.LineTo(new Point(x + w - extX, y));
        ctx.CubicBezierTo(
            new Point(x + w - extX + cX, y),
            new Point(x + w, y + extY - cY),
            new Point(x + w, y + extY));

        // Right edge -> Bottom-right continuous corner
        ctx.LineTo(new Point(x + w, y + h - extY));
        ctx.CubicBezierTo(
            new Point(x + w, y + h - extY + cY),
            new Point(x + w - extX + cX, y + h),
            new Point(x + w - extX, y + h));

        // Bottom edge -> Bottom-left continuous corner
        ctx.LineTo(new Point(x + extX, y + h));
        ctx.CubicBezierTo(
            new Point(x + extX - cX, y + h),
            new Point(x, y + h - extY + cY),
            new Point(x, y + h - extY));

        // Left edge -> Top-left continuous corner
        ctx.LineTo(new Point(x, y + extY));
        ctx.CubicBezierTo(
            new Point(x, y + extY - cY),
            new Point(x + extX - cX, y),
            new Point(x + extX, y));

        ctx.EndFigure(true);
        return g;
    }
}
