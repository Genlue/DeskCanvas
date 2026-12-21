using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed partial class ControlCenterView
{
    private void DrawHorizontalSlider(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double value, bool muted, bool supported,
        double radius, double iconScale, VisualMode mode, Color fgColor, bool showPercent)
    {
        var isHovered = supported && hoveredZone?.ItemType == type;
        var pct = (!supported || muted) ? 0.0 : Math.Clamp(value, 0.0, 100.0);
        var dimAlpha = supported ? 1.0 : 0.45;

        // Capsule mode: full-height pill slider aligned pixel-for-pixel with adjacent tiles, flat progress edge
        if (shape == ControlTileShape.Capsule)
        {
            var barRect = rect;
            var barH = barRect.Height;
            var barR = barH * 0.5;

            if (supported)
            {
                var leadZone = new Rect(barRect.X, barRect.Y, Math.Min(barH, barRect.Width * 0.4), barH);
                hitZones.Add(new HitZone(barRect, type, HitKind.Slider, IsVerticalSlider: false, LeadingIconRect: leadZone));
            }

            var troughColor = mode == VisualMode.FullColor
                ? Color.FromArgb(isHovered ? (byte)0x48 : (byte)0x38, 0x00, 0x00, 0x00)
                : WidgetHelper.WithAlpha(fgColor, isHovered ? 0.20 : 0.14);
            DrawGlassModule(ctx, barRect, barR, isPureCircle: false, troughColor, fgColor, false);

            var fillW = pct <= 0 ? 0.0 : Math.Clamp(barRect.Width * (pct / 100.0), 0.0, barRect.Width);
            if (fillW > 0.5)
            {
                var fillColor = mode switch
                {
                    VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.90),
                    VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.88)),
                    _ => Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
                };
                var clipGeo = BuildModuleGeometry(barRect, barR, isPureCircle: false);
                using (ctx.PushGeometryClip(clipGeo))
                {
                    ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new Rect(barRect.X, barRect.Y, fillW, barH));
                }
            }

            var iconCenter = new Point(barRect.X + barR * 0.92, barRect.Center.Y);
            var iconSize = Math.Clamp(barH * 0.40 * iconScale, 16.0, 24.0);
            var iconOnFill = fillW >= (iconCenter.X - barRect.X) + iconSize * 0.15;
            var iconColor = iconOnFill ? Color.Parse("#2C2C2E") : WidgetHelper.WithAlpha(fgColor, 0.90 * dimAlpha);
            DrawControlIcon(ctx, type, iconCenter, iconSize, new SolidColorBrush(iconColor), !muted && supported, value);

            if (showPercent && barRect.Width >= 100)
            {
                var pctLabel = supported ? $"{(int)Math.Round(pct)}%" : "--";
                var pctFt = new FormattedText(
                    pctLabel,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    Math.Clamp(barH * 0.24, 11.0, 13.5),
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.78 * dimAlpha)));
                var pctX = barRect.Right - pctFt.Width - Math.Clamp(barR * 0.58, 12.0, 20.0);
                var pctOnFill = fillW >= (pctX - barRect.X) + pctFt.Width * 0.45;
                if (pctOnFill)
                {
                    pctFt = new FormattedText(
                        pctLabel,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                        Math.Clamp(barH * 0.24, 11.0, 13.5),
                        new SolidColorBrush(Color.Parse("#2C2C2E")));
                }
                ctx.DrawText(pctFt, new Point(pctX, barRect.Center.Y - pctFt.Height * 0.5));
            }
            return;
        }

        // Squircle mode: graceful continuous-curvature card with header + nested flat-end slider
        var hasHeader = rect.Height >= 56.0;
        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var padX = Math.Clamp(modRect.Height * 0.16, 10.0, 14.0);
        var trackH = hasHeader
            ? Math.Clamp(modRect.Height * 0.36, 22.0, 28.0)
            : Math.Clamp(modRect.Height * 0.62, 22.0, 30.0);
        var trackY = hasHeader
            ? modRect.Bottom - padX * 0.85 - trackH
            : modRect.Center.Y - trackH * 0.5;
        var trackRect = new Rect(modRect.X + padX, trackY, Math.Max(36, modRect.Width - padX * 2), trackH);
        var trackR = trackH * 0.5;

        if (hasHeader)
        {
            var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
            var titleText = type == ControlItemType.Brightness
                ? (isZh ? "显示器" : "Display")
                : (isZh ? "声音" : "Sound");
            var hdrFt = new FormattedText(
                titleText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                Math.Clamp(modRect.Height * 0.165, 11.0, 13.0),
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.90)));
            var hdrY = modRect.Y + Math.Max(7.0, (trackRect.Y - modRect.Y - hdrFt.Height) * 0.52);
            ctx.DrawText(hdrFt, new Point(trackRect.X + 1.0, hdrY));

            if (showPercent)
            {
                var pctFt = new FormattedText(
                    supported ? $"{(int)Math.Round(pct)}%" : "--",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                    Math.Clamp(modRect.Height * 0.155, 10.5, 12.5),
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62 * dimAlpha)));
                ctx.DrawText(pctFt, new Point(trackRect.Right - pctFt.Width - 1.0, hdrY + (hdrFt.Height - pctFt.Height) * 0.5));
            }
        }

        if (supported)
        {
            var hitB = new Rect(trackRect.X, modRect.Y, trackRect.Width, modRect.Height);
            var leadZ = new Rect(trackRect.X, trackRect.Y - 4, trackH + 6, trackH + 8);
            hitZones.Add(new HitZone(hitB, type, HitKind.Slider, IsVerticalSlider: false, LeadingIconRect: leadZ));
        }

        var troughCol = mode == VisualMode.FullColor
            ? Color.FromArgb(0x3C, 0x00, 0x00, 0x00)
            : WidgetHelper.WithAlpha(fgColor, 0.16);
        var troughRim = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.16)), 0.75);
        ctx.DrawRectangle(new SolidColorBrush(troughCol), troughRim, new RoundedRect(trackRect, trackR));

        var fw = pct <= 0 ? 0.0 : Math.Clamp(trackRect.Width * (pct / 100.0), 0.0, trackRect.Width);
        if (fw > 0.5)
        {
            var fc = mode switch
            {
                VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.90),
                VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.88)),
                _ => Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
            };
            using (ctx.PushClip(new RoundedRect(trackRect, trackR)))
            {
                ctx.DrawRectangle(new SolidColorBrush(fc), null, new Rect(trackRect.X, trackRect.Y, fw, trackH));
            }
        }

        var ic = new Point(trackRect.X + trackR, trackRect.Center.Y);
        var iSize = Math.Clamp(trackH * 0.58 * iconScale, 13.0, 18.0);
        var onFill = fw >= trackR + iSize * 0.15;
        var col = onFill ? Color.Parse("#2C2C2E") : WidgetHelper.WithAlpha(fgColor, 0.86 * dimAlpha);
        DrawControlIcon(ctx, type, ic, iSize, new SolidColorBrush(col), !muted && supported, value);
    }

    private void DrawVerticalSlider(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double value, bool muted, bool supported,
        double radius, double iconScale, VisualMode mode, Color fgColor, bool showPercent)
    {
        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        if (supported)
        {
            var leadZone = new Rect(modRect.X, modRect.Bottom - Math.Min(modRect.Width, modRect.Height * 0.36), modRect.Width, Math.Min(modRect.Width, modRect.Height * 0.36));
            hitZones.Add(new HitZone(modRect, type, HitKind.Slider, IsVerticalSlider: true, LeadingIconRect: leadZone));
        }

        var dimAlpha = supported ? 1.0 : 0.45;
        var trackColor = mode == VisualMode.FullColor
            ? Color.FromArgb(0x38, 0x00, 0x00, 0x00)
            : WidgetHelper.WithAlpha(fgColor, 0.14);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, trackColor, fgColor, false);

        var pct = (!supported || muted) ? 0.0 : Math.Clamp(value, 0.0, 100.0);
        var fillH = pct <= 0 ? 0.0 : modRect.Height * (pct / 100.0);
        fillH = Math.Min(fillH, modRect.Height);

        if (fillH > 1)
        {
            var fillColor = mode switch
            {
                VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.88),
                VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.86)),
                _ => Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF),
            };
            var clipGeo = BuildModuleGeometry(modRect, modRadius, isPureCircle);
            using (ctx.PushGeometryClip(clipGeo))
            {
                ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new Rect(modRect.X, modRect.Bottom - fillH, modRect.Width, fillH));
            }
        }

        var isTall = modRect.Height > modRect.Width * 1.15;
        var minDim = Math.Min(modRect.Width, modRect.Height);
        var iconY = isTall ? modRect.Bottom - Math.Min(modRect.Width * 0.48, 28.0) : modRect.Center.Y;
        var iconOnFill = (modRect.Bottom - iconY) <= fillH - 4.0;
        var iconColor = iconOnFill
            ? Color.Parse("#2C2C2E")
            : WidgetHelper.WithAlpha(fgColor, 0.90 * dimAlpha);
        var iconSize = Math.Clamp(minDim * 0.38 * iconScale, 16, 32);
        DrawControlIcon(ctx, type, new Point(modRect.Center.X, iconY), iconSize, new SolidColorBrush(iconColor), !muted && supported, value);

        if (showPercent && isTall)
        {
            var fontSize = Math.Clamp(modRect.Width * 0.18, 11.0, 13.5);
            var pctColor = fillH >= modRect.Height - 28
                ? Color.Parse("#2C2C2E")
                : WidgetHelper.WithAlpha(fgColor, 0.82 * dimAlpha);
            var ft = new FormattedText(
                supported ? $"{(int)Math.Round(pct)}%" : "--",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                fontSize,
                new SolidColorBrush(pctColor));
            ctx.DrawText(ft, new Point(modRect.X + (modRect.Width - ft.Width) * 0.5, modRect.Y + 10));
        }
    }

    private Color ResolveModuleSurfaceFill(bool hovered, VisualMode mode, Color fgColor)
    {
        return mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, hovered ? 0.16 : 0.10),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Fill, WidgetHelper.WithAlpha(fgColor, 0.12)),
            _ => Color.FromArgb(hovered ? (byte)0x2C : (byte)0x1E, 0xFF, 0xFF, 0xFF),
        };
    }

    private Color ResolveCompactTileFill(ControlItemType type, bool active, bool hovered, VisualMode mode, Color fgColor)
    {
        if (!active)
            return ResolveModuleSurfaceFill(hovered, mode, fgColor);

        if (mode == VisualMode.ClearDimmed)
            return WidgetHelper.WithAlpha(fgColor, hovered ? 0.94 : 0.88);

        if (mode == VisualMode.Tinted)
            return WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Accent, fgColor);

        return type switch
        {
            ControlItemType.WiFi => Color.Parse("#0A84FF"),
            ControlItemType.Bluetooth => Color.Parse("#0A84FF"),
            ControlItemType.DarkMode => Color.Parse("#5E5CE6"),
            ControlItemType.DesktopIcons => Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF),
            ControlItemType.Microphone => snapshot.IsMicMuted ? Color.Parse("#FF453A") : Color.Parse("#FF9F0A"),
            _ => Color.Parse("#0A84FF"),
        };
    }

    private IBrush ResolveCompactTileGlyphBrush(ControlItemType type, bool active, VisualMode mode, Color fgColor)
    {
        if (!active) return new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.88));
        if (mode == VisualMode.ClearDimmed) return Brushes.Black;
        if (mode == VisualMode.Tinted)
            return new SolidColorBrush(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.OnAccent, Colors.Black));
        if (type == ControlItemType.DesktopIcons)
            return new SolidColorBrush(Color.Parse("#1C1C1E"));
        return Brushes.White;
    }

    private bool IsToggleActive(ControlItemType type) => type switch
    {
        ControlItemType.WiFi => snapshot.IsWifiEnabled,
        ControlItemType.Bluetooth => snapshot.IsBluetoothEnabled,
        ControlItemType.DarkMode => snapshot.IsSystemDarkMode,
        ControlItemType.DesktopIcons => snapshot.AreDesktopIconsVisible,
        ControlItemType.Microphone => !snapshot.IsMicMuted,
        _ => false,
    };

    private static string GetShortLabel(ControlItemType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return type switch
        {
            ControlItemType.Brightness => isZh ? "显示亮度" : "Display",
            ControlItemType.Volume => isZh ? "声音" : "Sound",
            ControlItemType.AudioOutput => isZh ? "音频输出" : "Audio Output",
            ControlItemType.Microphone => isZh ? "麦克风" : "Mic",
            ControlItemType.WiFi => "Wi-Fi",
            ControlItemType.Bluetooth => isZh ? "蓝牙" : "Bluetooth",
            ControlItemType.DarkMode => isZh ? "深色模式" : "Dark Mode",
            ControlItemType.DesktopIcons => isZh ? "桌面图标" : "Icons",
            _ => type.ToString(),
        };
    }

    private string GetSubtitle(ControlItemType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return type switch
        {
            ControlItemType.WiFi => snapshot.WifiSubtitle,
            ControlItemType.Bluetooth => snapshot.BluetoothSubtitle,
            ControlItemType.Microphone => snapshot.IsMicMuted ? (isZh ? "已静音" : "Muted") : (isZh ? "收音中" : "Live"),
            ControlItemType.DarkMode => snapshot.IsSystemDarkMode ? (isZh ? "深色" : "Dark") : (isZh ? "浅色" : "Light"),
            ControlItemType.DesktopIcons => snapshot.AreDesktopIconsVisible ? (isZh ? "显示" : "Visible") : (isZh ? "隐藏" : "Hidden"),
            _ => string.Empty,
        };
    }

    private static void DrawControlIcon(
        DrawingContext ctx, ControlItemType type, Point c, double size,
        IBrush brush, bool active, double level = 75)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var s = size / 24.0;
        Point P(double x, double y) => new(c.X + (x - 12.0) * s, c.Y + (y - 12.0) * s);

        switch (type)
        {
            case ControlItemType.WiFi:
            {
                ctx.DrawEllipse(brush, null, P(12, 18.2), 1.3 * s, 1.3 * s);
                double[] radii = [4.4, 8.0, 11.4];
                foreach (var rr in radii)
                {
                    var rad = rr * s;
                    var start = new Point(P(12, 18.2).X - rad * 0.707, P(12, 18.2).Y - rad * 0.707);
                    var end = new Point(P(12, 18.2).X + rad * 0.707, P(12, 18.2).Y - rad * 0.707);
                    var arc = new StreamGeometry();
                    using (var gc = arc.Open())
                    {
                        gc.BeginFigure(start, false);
                        gc.ArcTo(end, new Size(rad, rad), 0, false, SweepDirection.Clockwise);
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, arc);
                }
                if (!active)
                    ctx.DrawLine(pen, P(4, 4), P(20, 20));
                break;
            }
            case ControlItemType.Bluetooth:
            {
                var g = new StreamGeometry();
                using (var gc = g.Open())
                {
                    gc.BeginFigure(P(7.5, 7.8), false);
                    gc.LineTo(P(16.5, 16.0));
                    gc.LineTo(P(12.0, 20.2));
                    gc.LineTo(P(12.0, 3.8));
                    gc.LineTo(P(16.5, 8.0));
                    gc.LineTo(P(7.5, 16.2));
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, g);
                break;
            }
            case ControlItemType.Brightness:
            {
                ctx.DrawEllipse(null, pen, P(12, 12), 4.0 * s, 4.0 * s);
                for (var i = 0; i < 8; i++)
                {
                    var ang = i * Math.PI / 4.0;
                    var cos = Math.Cos(ang);
                    var sin = Math.Sin(ang);
                    ctx.DrawLine(pen,
                        new Point(c.X + cos * 6.8 * s, c.Y + sin * 6.8 * s),
                        new Point(c.X + cos * 9.5 * s, c.Y + sin * 9.5 * s));
                }
                break;
            }
            case ControlItemType.Volume:
            {
                var spk = new StreamGeometry();
                using (var gc = spk.Open())
                {
                    gc.BeginFigure(P(4.2, 9.5), true);
                    gc.LineTo(P(8.0, 9.5));
                    gc.LineTo(P(12.6, 5.8));
                    gc.LineTo(P(12.6, 18.2));
                    gc.LineTo(P(8.0, 14.5));
                    gc.LineTo(P(4.2, 14.5));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(brush, pen, spk);

                if (!active || level <= 0.5)
                {
                    ctx.DrawLine(pen, P(16.0, 9.6), P(20.2, 14.4));
                    ctx.DrawLine(pen, P(20.2, 9.6), P(16.0, 14.4));
                }
                else
                {
                    DrawSoundWave(ctx, P(13.2, 12.0), 3.2 * s, pen);
                    if (level >= 45)
                        DrawSoundWave(ctx, P(13.2, 12.0), 6.2 * s, pen);
                }
                break;
            }
            case ControlItemType.AudioOutput:
            {
                var r = 6.8 * s;
                var arch = new StreamGeometry();
                using (var gc = arch.Open())
                {
                    gc.BeginFigure(new Point(c.X - r, c.Y + 1.0 * s), false);
                    gc.ArcTo(new Point(c.X + r, c.Y + 1.0 * s), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, arch);
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X - r - 1.2 * s, c.Y + 0.5 * s, 3.2 * s, 6.2 * s), 1.4 * s));
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X + r - 2.0 * s, c.Y + 0.5 * s, 3.2 * s, 6.2 * s), 1.4 * s));
                break;
            }
            case ControlItemType.Microphone:
            {
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(P(9.0, 3.6).X, P(9.0, 3.6).Y, 6.0 * s, 10.0 * s), 3.0 * s));
                var cradle = new StreamGeometry();
                using (var gc = cradle.Open())
                {
                    gc.BeginFigure(P(6.6, 11.4), false);
                    gc.ArcTo(P(17.4, 11.4), new Size(5.4 * s, 5.4 * s), 0, false, SweepDirection.CounterClockwise);
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, cradle);
                ctx.DrawLine(pen, P(12.0, 16.8), P(12.0, 20.2));
                ctx.DrawLine(pen, P(8.6, 20.2), P(15.4, 20.2));
                if (!active)
                    ctx.DrawLine(pen, P(4.2, 4.2), P(19.8, 19.8));
                break;
            }
            case ControlItemType.DarkMode:
            {
                ctx.DrawEllipse(null, pen, P(12, 12), 7.8 * s, 7.8 * s);
                var half = new StreamGeometry();
                using (var gc = half.Open())
                {
                    gc.BeginFigure(P(12, 4.2), true);
                    gc.ArcTo(P(12, 19.8), new Size(7.8 * s, 7.8 * s), 0, false, active ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(brush, null, half);
                break;
            }
            case ControlItemType.DesktopIcons:
            {
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(P(3.4, 4.6).X, P(3.4, 4.6).Y, 17.2 * s, 11.8 * s), 2.0 * s));
                ctx.DrawLine(pen, P(12.0, 16.4), P(12.0, 19.6));
                ctx.DrawLine(pen, P(8.0, 19.6), P(16.0, 19.6));
                if (active)
                {
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(6.6, 7.2).X, P(6.6, 7.2).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(10.6, 7.2).X, P(10.6, 7.2).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(6.6, 11.0).X, P(6.6, 11.0).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(10.6, 11.0).X, P(10.6, 11.0).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                }
                else
                {
                    ctx.DrawLine(pen, P(4.2, 4.2), P(19.8, 19.8));
                }
                break;
            }
        }
    }

    private static void DrawSoundWave(DrawingContext ctx, Point origin, double radius, Pen pen)
    {
        var start = new Point(origin.X + radius * 0.707, origin.Y - radius * 0.707);
        var end = new Point(origin.X + radius * 0.707, origin.Y + radius * 0.707);
        var arc = new StreamGeometry();
        using (var gc = arc.Open())
        {
            gc.BeginFigure(start, false);
            gc.ArcTo(end, new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            gc.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, arc);
    }

}
