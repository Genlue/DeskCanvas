using Avalonia;
using Avalonia.Media;
using DeskWidgets.Helpers;

namespace DeskWidgets.Views;

/// <summary>
/// Shared geometry, cached timezone resolution, and Apple-style analog hand drawing
/// for ClockI / ClockII / ClockIII widgets.
/// </summary>
internal static class ClockDrawHelper
{
    public static TimeZoneInfo? TryResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return null;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch
        {
            return null;
        }
    }

    public static DateTime NowIn(TimeZoneInfo? tz) =>
        tz != null ? TimeZoneInfo.ConvertTime(DateTime.Now, tz) : DateTime.Now;

    public static double RoundedRectRadius(double angleRad, double halfW, double halfH, double cornerR)
    {
        var ax = Math.Abs(Math.Cos(angleRad));
        var ay = Math.Abs(Math.Sin(angleRad));
        var tx = ax > 1e-9 ? halfW / ax : double.PositiveInfinity;
        var ty = ay > 1e-9 ? halfH / ay : double.PositiveInfinity;
        var tBox = Math.Min(tx, ty);

        var rc = Math.Clamp(cornerR, 0.0, Math.Min(halfW, halfH));
        var cx0 = halfW - rc;
        var cy0 = halfH - rc;
        var px = tBox * ax;
        var py = tBox * ay;
        if (px <= cx0 || py <= cy0)
            return tBox;

        var b = ax * cx0 + ay * cy0;
        var c = cx0 * cx0 + cy0 * cy0 - rc * rc;
        var disc = Math.Max(0.0, b * b - c);
        return b + Math.Sqrt(disc);
    }

    public static void DrawAppleHand(
        DrawingContext ctx,
        Point center,
        double angle,
        double stemEnd,
        double tipLen,
        double stemWidth,
        double paddleWidth,
        Color inkColor,
        VisualMode mode,
        byte shadowAlpha = 0x28,
        double shadowOffsetY = 1.4)
    {
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        var stemPt = new Point(center.X + cos * stemEnd, center.Y + sin * stemEnd);
        var tipPt = new Point(center.X + cos * tipLen, center.Y + sin * tipLen);

        if (mode == VisualMode.FullColor)
        {
            var shadowPen = PaintCache.Pen(Color.FromArgb(shadowAlpha, 0, 0, 0), paddleWidth, PenLineCap.Round);
            ctx.DrawLine(
                shadowPen,
                new Point(stemPt.X, stemPt.Y + shadowOffsetY),
                new Point(tipPt.X, tipPt.Y + shadowOffsetY));
        }

        ctx.DrawLine(PaintCache.Pen(inkColor, stemWidth, PenLineCap.Round), center, stemPt);
        ctx.DrawLine(PaintCache.Pen(inkColor, paddleWidth, PenLineCap.Round), stemPt, tipPt);
    }
}
