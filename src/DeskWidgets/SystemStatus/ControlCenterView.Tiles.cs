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
    private void RenderPlacedTile(
        DrawingContext ctx,
        Rect rect,
        ControlItemType type,
        ControlTileShape shape,
        double radius,
        double iconScale,
        VisualMode mode,
        Color fgColor)
    {
        if (type is ControlItemType.Brightness or ControlItemType.Volume)
        {
            var supported = type == ControlItemType.Brightness ? snapshot.BrightnessSupported : snapshot.Volume.HasValue;
            var val = type == ControlItemType.Brightness ? snapshot.Brightness : (snapshot.Volume ?? 0);
            var muted = type == ControlItemType.Volume && snapshot.IsMuted;

            if (rect.Width > rect.Height * 1.15)
            {
                DrawHorizontalSlider(ctx, rect, type, shape, val, muted, supported, radius, iconScale, mode, fgColor, model.ShowSliderPercent);
            }
            else
            {
                DrawVerticalSlider(ctx, rect, type, shape, val, muted, supported, radius, iconScale, mode, fgColor, model.ShowSliderPercent);
            }
            return;
        }

        if (type == ControlItemType.AudioOutput)
        {
            if (rect.Width > rect.Height * 1.2)
                DrawAudioOutputPill(ctx, rect, shape, radius, iconScale, mode, fgColor);
            else
                DrawCompactAudioOutputTile(ctx, rect, shape, radius, iconScale, mode, fgColor);
            return;
        }

        if (rect.Width > rect.Height * 1.25)
            DrawWideTogglePill(ctx, rect, type, shape, radius, iconScale, mode, fgColor);
        else
            DrawCompactToggleTile(ctx, rect, type, shape, radius, iconScale, mode, fgColor);
    }

    private static Rect ResolveShapeRect(Rect rect, ControlTileShape shape, out double shapeRadius, out bool isPureCircle, double baseRadius)
    {
        var minDim = Math.Min(rect.Width, rect.Height);
        var isSquareLike = Math.Abs(rect.Width - rect.Height) <= 18.0;

        if (shape == ControlTileShape.Capsule)
        {
            if (isSquareLike && minDim <= 130.0)
            {
                var dia = minDim * 0.94;
                shapeRadius = dia * 0.5;
                isPureCircle = true;
                return new Rect(rect.Center.X - dia * 0.5, rect.Center.Y - dia * 0.5, dia, dia);
            }

            // Elongated bar (2x1, 1x2, 4x1) -> full continuous capsule; large 2x2 -> deep graceful squircle
            isPureCircle = false;
            shapeRadius = isSquareLike ? minDim * 0.28 : minDim * 0.5;
            return rect;
        }

        // Apple continuous-curvature squircle
        isPureCircle = false;
        shapeRadius = Math.Clamp(baseRadius, minDim * 0.22, minDim * 0.34);
        return rect;
    }

    private static Geometry BuildModuleGeometry(Rect rect, double radius, bool isPureCircle)
    {
        if (isPureCircle)
            return new EllipseGeometry(rect);
        return WidgetHelper.CreateContinuousSquircle(rect, radius, smoothing: 0.62);
    }

    private static void DrawGlassModule(DrawingContext ctx, Rect rect, double radius, bool isPureCircle, Color fill, Color fgColor, bool activeAccent)
    {
        var fillGeo = BuildModuleGeometry(rect, radius, isPureCircle);
        ctx.DrawGeometry(new SolidColorBrush(fill), null, fillGeo);

        var rimAlpha = activeAccent ? 0.22 : 0.14;
        var rimPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, rimAlpha)), 0.75);
        var rimGeo = BuildModuleGeometry(rect.Deflate(0.375), Math.Max(1.0, radius - 0.375), isPureCircle);
        ctx.DrawGeometry(null, rimPen, rimGeo);
    }

    private void DrawCompactToggleTile(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var active = IsToggleActive(type);
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, type, HitKind.Toggle));

        var minDim = Math.Min(rect.Width, rect.Height);
        var showLabel = model.ShowLabels && rect.Height >= 54;
        var btnRect = ResolveShapeRect(rect, shape, out var btnRadius, out var isPureCircle, radius);

        var fill = ResolveCompactTileFill(type, active, isHovered, mode, fgColor);
        DrawGlassModule(ctx, btnRect, btnRadius, isPureCircle, fill, fgColor, active);

        var glyphBrush = ResolveCompactTileGlyphBrush(type, active, mode, fgColor);
        var iconSize = showLabel
            ? Math.Clamp(minDim * 0.33 * iconScale, 16, 32)
            : Math.Clamp(minDim * 0.40 * iconScale, 19, 40);
        var iconY = showLabel ? btnRect.Y + btnRect.Height * 0.39 : btnRect.Center.Y;
        DrawControlIcon(ctx, type, new Point(btnRect.Center.X, iconY), iconSize, glyphBrush, active);

        if (showLabel)
        {
            var fontSize = Math.Clamp(minDim * 0.15, 10.5, 13.0);
            var lbl = new FormattedText(
                GetShortLabel(type),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                fontSize,
                glyphBrush)
            {
                MaxTextWidth = Math.Max(28, btnRect.Width - 12),
                MaxTextHeight = fontSize + 5,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(lbl, new Point(btnRect.X + (btnRect.Width - lbl.Width) * 0.5, btnRect.Bottom - lbl.Height - Math.Max(6, btnRect.Height * 0.095)));
        }
    }

    private void DrawCompactAudioOutputTile(
        DrawingContext ctx, Rect rect, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, ControlItemType.AudioOutput, HitKind.AudioOutput));

        var minDim = Math.Min(rect.Width, rect.Height);
        var showLabel = model.ShowLabels && rect.Height >= 54;
        var btnRect = ResolveShapeRect(rect, shape, out var btnRadius, out var isPureCircle, radius);

        var fill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, btnRect, btnRadius, isPureCircle, fill, fgColor, false);

        IBrush glyphBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.92));
        var iconSize = showLabel
            ? Math.Clamp(minDim * 0.33 * iconScale, 16, 32)
            : Math.Clamp(minDim * 0.40 * iconScale, 19, 40);
        var iconY = showLabel ? btnRect.Y + btnRect.Height * 0.39 : btnRect.Center.Y;
        DrawControlIcon(ctx, ControlItemType.AudioOutput, new Point(btnRect.Center.X, iconY), iconSize, glyphBrush, true);

        if (showLabel)
        {
            var fontSize = Math.Clamp(minDim * 0.145, 10.5, 13.0);
            var lbl = new FormattedText(
                snapshot.CurrentAudioName,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                fontSize,
                glyphBrush)
            {
                MaxTextWidth = Math.Max(28, btnRect.Width - 12),
                MaxTextHeight = fontSize + 5,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(lbl, new Point(btnRect.X + (btnRect.Width - lbl.Width) * 0.5, btnRect.Bottom - lbl.Height - Math.Max(6, btnRect.Height * 0.095)));
        }
    }

    private void DrawWideTogglePill(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var active = IsToggleActive(type);
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, type, HitKind.Toggle));

        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var cy = modRect.Center.Y;
        var badgeDia = Math.Clamp(modRect.Height * 0.62, 28, 42);
        var badgeFill = ResolveCompactTileFill(type, active, hovered: false, mode, fgColor);
        var badgeGlyph = ResolveCompactTileGlyphBrush(type, active, mode, fgColor);
        var iconSize = Math.Clamp(badgeDia * 0.54 * iconScale, 15, 24);

        if (!model.ShowLabels)
        {
            var centerBadge = new Point(modRect.Center.X, cy);
            ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, centerBadge, badgeDia * 0.5, badgeDia * 0.5);
            DrawControlIcon(ctx, type, centerBadge, iconSize, badgeGlyph, active);
            return;
        }

        var leadPad = shape == ControlTileShape.Capsule
            ? Math.Max(10, (modRect.Height - badgeDia) * 0.5)
            : Math.Max(12, modRect.Height * 0.18);
        var badgeCenter = new Point(modRect.X + leadPad + badgeDia * 0.5, cy);
        ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, badgeCenter, badgeDia * 0.5, badgeDia * 0.5);
        DrawControlIcon(ctx, type, badgeCenter, iconSize, badgeGlyph, active);

        var titleSize = Math.Clamp(modRect.Height * 0.21, 12.0, 14.5);
        var subSize = Math.Clamp(modRect.Height * 0.165, 10.5, 12.5);
        var textX = badgeCenter.X + badgeDia * 0.5 + 10;
        var maxW = Math.Max(36, modRect.Right - textX - 14);

        IBrush titleBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.95));
        IBrush subBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62));

        var title = new FormattedText(
            GetShortLabel(type),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            titleSize,
            titleBrush)
        {
            MaxTextWidth = maxW,
            MaxTextHeight = titleSize + 5,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new FormattedText(
            GetSubtitle(type),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
            subSize,
            subBrush)
        {
            MaxTextWidth = maxW,
            MaxTextHeight = subSize + 4,
            Trimming = TextTrimming.CharacterEllipsis,
        };

        var stackH = title.Height + sub.Height + 1;
        ctx.DrawText(title, new Point(textX, cy - stackH * 0.5));
        ctx.DrawText(sub, new Point(textX, cy - stackH * 0.5 + title.Height + 1));
    }

    private void DrawAudioOutputPill(
        DrawingContext ctx, Rect rect, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, ControlItemType.AudioOutput, HitKind.AudioOutput));

        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var cy = modRect.Center.Y;
        var badgeDia = Math.Clamp(modRect.Height * 0.60, 26, 40);
        var leadPad = shape == ControlTileShape.Capsule
            ? Math.Max(10, (modRect.Height - badgeDia) * 0.5)
            : Math.Max(12, modRect.Height * 0.18);
        var badgeCenter = new Point(modRect.X + leadPad + badgeDia * 0.5, cy);
        var badgeFill = mode == VisualMode.FullColor
            ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)
            : WidgetHelper.WithAlpha(fgColor, 0.14);
        ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, badgeCenter, badgeDia * 0.5, badgeDia * 0.5);

        IBrush brush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94));
        var iconSize = Math.Clamp(badgeDia * 0.54 * iconScale, 15, 24);
        DrawControlIcon(ctx, ControlItemType.AudioOutput, badgeCenter, iconSize, brush, true);

        var fontSize = Math.Clamp(modRect.Height * 0.205, 12.0, 14.0);
        var textX = badgeCenter.X + badgeDia * 0.5 + 10;
        var nameFt = new FormattedText(
            snapshot.CurrentAudioName,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            fontSize,
            brush)
        {
            MaxTextWidth = Math.Max(40, modRect.Right - textX - 24),
            MaxTextHeight = fontSize + 6,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        ctx.DrawText(nameFt, new Point(textX, cy - nameFt.Height * 0.5));

        var chevPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.52)), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var cx = modRect.Right - 16;
        ctx.DrawLine(chevPen, new Point(cx - 3.0, cy - 4.0), new Point(cx + 2.0, cy));
        ctx.DrawLine(chevPen, new Point(cx + 2.0, cy), new Point(cx - 3.0, cy + 4.0));
    }

}
