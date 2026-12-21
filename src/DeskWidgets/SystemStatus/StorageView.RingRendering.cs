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

public sealed partial class StorageView
{
    private void RenderRingSmallSingle(
        DrawingContext ctx, double w, double h, DriveEntry d,
        VisualMode mode, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.085, 13, 18);
        RegisterHit(new Rect(pad, pad, w - pad * 2, h - pad * 2), d.RootPath, ctx, fgColor, 12);

        var ringRadius = Math.Min(w, h) * 0.195;
        var ringCenter = new Point(pad + ringRadius, pad + ringRadius);
        var strokeW = Math.Clamp(ringRadius * 0.18, 5.0, 8.0);
        DrawDriveRing(ctx, ringCenter, ringRadius, strokeW, d, mode, fgColor, trackColor);

        var pctSize = Math.Clamp(Math.Min(w, h) * 0.21, 24, 36);
        var bigText = model.TextFormat == StorageTextFormat.FreeSpace
            ? StorageService.FormatBytes(d.FreeBytes, compact: true)
            : $"{d.UsedPercent}%";
        var bigFt = new FormattedText(
            bigText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            pctSize,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
        ctx.DrawText(bigFt, new Point(pad - 1, h - pad - bigFt.Height + 2));
    }

    private void RenderRingSmallGrid(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.075, 11, 14);
        var gap = 7.0;
        var cellW = (w - pad * 2 - gap) / 2.0;
        var cellH = (h - pad * 2 - gap) / 2.0;
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var tileR = Math.Clamp(outerR - pad, 10.0, 14.0);
        var ringRadius = Math.Clamp(Math.Min(cellW, cellH) * 0.30, 15.0, 22.0);
        var strokeW = Math.Clamp(ringRadius * 0.20, 3.8, 5.2);

        for (var i = 0; i < 4; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var cell = new Rect(pad + col * (cellW + gap), pad + row * (cellH + gap), cellW, cellH);
            var d = i < drives.Count ? drives[i] : null;
            if (d != null)
            {
                DrawElevatedCard(ctx, cell, tileR, mode, isDark, fgColor);
                RegisterHit(cell, d.RootPath, ctx, fgColor, tileR);
            }
            var ringCenter = new Point(cell.Center.X, cell.Y + cellH * 0.42);
            if (d != null)
            {
                DrawLetterRing(ctx, ringCenter, ringRadius, strokeW, d, ResolveUsageColor(d.UsedPercent, mode, fgColor), fgColor, trackColor);
                var lbl = new FormattedText(
                    model.TextFormat == StorageTextFormat.Percentage
                        ? $"{d.UsedPercent}%"
                        : StorageService.FormatBytes(d.FreeBytes, compact: true),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    10.2,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.84)));
                ctx.DrawText(lbl, new Point(cell.Center.X - lbl.Width * 0.5, ringCenter.Y + ringRadius + 4));
            }
            else
            {
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), ringCenter, ringRadius, ringRadius);
            }
        }
    }

    private void RenderRingMediumRow(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(h * 0.08, 12, 16);
        var gap = 8.0;
        var slotCount = Math.Clamp(drives.Count, 2, 4);
        var cardW = (w - pad * 2 - (slotCount - 1) * gap) / slotCount;
        var cardH = h - pad * 2;
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var tileR = Math.Clamp(outerR - pad, 11.0, 15.0);
        var ringRadius = Math.Clamp(Math.Min(cardW * 0.30, cardH * 0.27), 18.0, 26.0);
        var strokeW = Math.Clamp(ringRadius * 0.19, 4.2, 5.8);

        var titleTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var subTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular);

        for (var i = 0; i < slotCount; i++)
        {
            var cardRect = new Rect(pad + i * (cardW + gap), pad, cardW, cardH);
            var d = i < drives.Count ? drives[i] : null;
            if (d != null)
            {
                DrawElevatedCard(ctx, cardRect, tileR, mode, isDark, fgColor);
                RegisterHit(cardRect, d.RootPath, ctx, fgColor, tileR);
            }

            var ringCenter = new Point(cardRect.Center.X, cardRect.Y + cardH * 0.38);
            if (d != null)
            {
                DrawLetterRing(ctx, ringCenter, ringRadius, strokeW, d, ResolveUsageColor(d.UsedPercent, mode, fgColor), fgColor, trackColor);

                var primary = new FormattedText(
                    model.TextFormat == StorageTextFormat.Percentage
                        ? $"{d.UsedPercent}%"
                        : StorageService.FormatBytes(d.FreeBytes, compact: true),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    titleTf,
                    12.5,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
                var py = ringCenter.Y + ringRadius + 7;
                ctx.DrawText(primary, new Point(cardRect.Center.X - primary.Width * 0.5, py));

                var sub = new FormattedText(
                    CleanVolumeName(d),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    subTf,
                    10.2,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)))
                {
                    MaxTextWidth = Math.Max(36, cardW - 14),
                    MaxTextHeight = 14,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                ctx.DrawText(sub, new Point(cardRect.Center.X - sub.Width * 0.5, py + primary.Height + 1));
            }
            else
            {
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), ringCenter, ringRadius, ringRadius);
            }
        }
    }

    private void RenderRingLargeList(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        RenderBarLarge(ctx, w, h, mode, isDark, fgColor, fgBrush, trackColor);
    }

    private void DrawDriveRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        DriveEntry? d, VisualMode mode, Color fgColor, Color trackColor)
    {
        ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), center, radius, radius);
        if (d == null) return;

        var ringColor = ResolveUsageColor(d.UsedPercent, mode, fgColor);
        var pct = Math.Clamp(d.UsedPercent, 0, 100);
        if (pct >= 100)
        {
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(ringColor), strokeW), center, radius, radius);
        }
        else if (pct > 0)
        {
            var startRad = -Math.PI / 2.0;
            var sweepRad = (pct / 100.0) * 2.0 * Math.PI;
            var endRad = startRad + sweepRad;
            var startPt = new Point(center.X + Math.Cos(startRad) * radius, center.Y + Math.Sin(startRad) * radius);
            var endPt = new Point(center.X + Math.Cos(endRad) * radius, center.Y + Math.Sin(endRad) * radius);

            var arc = new StreamGeometry();
            using (var gc = arc.Open())
            {
                gc.BeginFigure(startPt, false);
                gc.ArcTo(endPt, new Size(radius, radius), 0, sweepRad > Math.PI, SweepDirection.Clockwise);
                gc.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(ringColor), strokeW, lineCap: PenLineCap.Round), arc);
        }

        DrawDriveGlyph(ctx, d.Kind, center, radius * 0.88, new SolidColorBrush(fgColor));
    }

    private void RegisterHit(Rect rect, string rootPath, DrawingContext ctx, Color fgColor, double radius)
    {
        hitTargets.Add((rect, rootPath));
        if (model.DoubleClickToOpen && string.Equals(hoveredRootPath, rootPath, StringComparison.OrdinalIgnoreCase))
        {
            var geo = WidgetHelper.CreateContinuousSquircle(rect, radius);
            ctx.DrawGeometry(
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.08)),
                null,
                geo);
        }
    }

    private Color ResolveUsageColor(int percent, VisualMode mode, Color monoFg)
    {
        if (mode != VisualMode.FullColor)
            return monoFg;

        if (!model.UseWarningColors)
            return Color.Parse("#0A84FF");

        if (percent > 90) return Color.Parse("#FF453A");
        if (percent > 80) return Color.Parse("#FF9F0A");
        return Color.Parse("#0A84FF");
    }

    private static void DrawDriveGlyph(DrawingContext ctx, DriveKind kind, Point c, double size, IBrush brush)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var s = size;

        switch (kind)
        {
            case DriveKind.Removable:
            {
                var head = new Rect(c.X - 0.18 * s, c.Y - 0.38 * s, 0.36 * s, 0.22 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(head, 0.04 * s));
                var body = new Rect(c.X - 0.26 * s, c.Y - 0.16 * s, 0.52 * s, 0.54 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.12 * s));
                var dotR = Math.Max(0.9, 0.045 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X, c.Y + 0.22 * s), dotR, dotR);
                break;
            }
            case DriveKind.Network:
            {
                var box = new Rect(c.X - 0.32 * s, c.Y - 0.36 * s, 0.64 * s, 0.40 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(box, 0.10 * s));
                var dotR = Math.Max(0.85, 0.04 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X + 0.16 * s, c.Y - 0.16 * s), dotR, dotR);
                ctx.DrawLine(pen, new Point(c.X, c.Y + 0.04 * s), new Point(c.X, c.Y + 0.24 * s));
                ctx.DrawLine(pen, new Point(c.X - 0.34 * s, c.Y + 0.28 * s), new Point(c.X - 0.09 * s, c.Y + 0.28 * s));
                ctx.DrawLine(pen, new Point(c.X + 0.09 * s, c.Y + 0.28 * s), new Point(c.X + 0.34 * s, c.Y + 0.28 * s));
                ctx.DrawEllipse(null, pen, new Point(c.X, c.Y + 0.28 * s), 0.075 * s, 0.075 * s);
                break;
            }
            default:
            {
                var body = new Rect(c.X - 0.40 * s, c.Y - 0.27 * s, 0.80 * s, 0.54 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.10 * s));
                ctx.DrawLine(pen, new Point(c.X - 0.40 * s, c.Y + 0.04 * s), new Point(c.X + 0.40 * s, c.Y + 0.04 * s));
                var dotR = Math.Max(0.95, 0.04 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X + 0.22 * s, c.Y + 0.155 * s), dotR, dotR);
                if (kind == DriveKind.System)
                    ctx.DrawLine(pen, new Point(c.X - 0.24 * s, c.Y + 0.155 * s), new Point(c.X - 0.04 * s, c.Y + 0.155 * s));
                break;
            }
        }
    }

    protected override void OnDispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
