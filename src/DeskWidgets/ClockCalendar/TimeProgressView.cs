using System;
using System.Collections.Generic;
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

namespace DeskWidgets.Views;

/// <summary>
/// macOS Tahoe / Apple Fitness &amp; Screen Time aesthetic Time Progress widget.
/// Supports Year, Month, Week, Day, and Life dot-matrix progress across 2×2, 4×2, and 4×4 spans.
/// </summary>
public sealed class TimeProgressView : FixedWidgetBase<TimeProgressModel>
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private TimeProgressModel model => Model;

    // Cached snapshot for rendering & hover hit-testing
    private ProgressSnapshot snapshot;
    private Rect lastMatrixRect;
    private int lastCols;
    private int lastRows;
    private double lastCellSize;
    private double lastOffsetX;
    private double lastOffsetY;
    private int? hoveredDotIndex;

    private static bool IsZh =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

    private readonly record struct ProgressSnapshot(
        string Title,
        string ModeBadge,
        string CountText,
        string RemainingSummary,
        double Fraction,
        string PercentageText,
        int TotalDots,
        int PassedDots,
        bool HasCurrentDot,
        int PreferredColumns,
        Func<int, string> TooltipFunc);

    public TimeProgressView() : this(new TimeProgressModel(), null) { }

    public TimeProgressView(TimeProgressModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        snapshot = ComputeSnapshot(Model, DateTime.Now);
        RegisterTimer(TimeSpan.FromSeconds(15), () =>
        {
            snapshot = ComputeSnapshot(Model, DateTime.Now);
            InvalidateVisual();
        });
    }

    protected override void OnAttached()
    {
        snapshot = ComputeSnapshot(Model, DateTime.Now);
        InvalidateVisual();
    }

    protected override void OnModelUpdated(TimeProgressModel previous, TimeProgressModel current, WidgetLayout layout)
    {
        snapshot = ComputeSnapshot(current, DateTime.Now);
    }

    protected override void OnActiveStateChanged(bool isActive)
    {
        if (isActive)
        {
            snapshot = ComputeSnapshot(Model, DateTime.Now);
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (lastCellSize <= 0 || snapshot.TotalDots <= 0)
            return;

        var pt = e.GetPosition(this);
        var localX = pt.X - lastOffsetX;
        var localY = pt.Y - lastOffsetY;

        int? nextHover = null;
        if (lastMatrixRect.Contains(pt) && localX >= 0 && localY >= 0)
        {
            var col = (int)(localX / lastCellSize);
            var row = (int)(localY / lastCellSize);
            if (col >= 0 && col < lastCols && row >= 0 && row < lastRows)
            {
                var idx = row * lastCols + col;
                if (idx >= 0 && idx < snapshot.TotalDots)
                    nextHover = idx;
            }
        }

        if (nextHover == hoveredDotIndex)
            return;

        hoveredDotIndex = nextHover;
        InvalidateVisual();

        if (nextHover is { } idxHit)
        {
            var tip = snapshot.TooltipFunc(idxHit);
            if (!string.IsNullOrEmpty(tip))
            {
                ToolTip.SetTip(this, tip);
                ToolTip.SetIsOpen(this, true);
                return;
            }
        }

        ToolTip.SetIsOpen(this, false);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hoveredDotIndex != null)
        {
            hoveredDotIndex = null;
            InvalidateVisual();
        }
        ToolTip.SetIsOpen(this, false);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 10 || h <= 10) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);

        // Card surface in FullColor; transparent glass in ClearDimmed/Tinted
        if (mode == VisualMode.FullColor)
        {
            var cardBg = WidgetHelper.FullColorCardBackground(isDark);
            var border = isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
            context.DrawRectangle(
                new SolidColorBrush(cardBg),
                new Pen(new SolidColorBrush(border), 0.75),
                new Rect(0.375, 0.375, w - 0.75, h - 0.75),
                radius, radius);
        }

        var palette = ResolvePalette(mode, isDark);

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, radius, palette);
                break;
            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, radius, palette);
                break;
            default:
                RenderLarge4x4(context, w, h, radius, palette);
                break;
        }
    }

    private readonly record struct Palette(
        Color PrimaryText,
        Color SecondaryText,
        Color TertiaryText,
        Color SurfaceElevated,
        Color SurfaceBorder,
        Color TrackBg,
        Color PassedDot,
        Color CurrentDot,
        Color RemainingDot,
        Color AccentBadgeBg,
        Color AccentBadgeFg);

    private (Color Passed, Color Current, Color? CustomRemaining) ResolveConfiguredColors(bool isDark)
    {
        Color passed;
        Color current;
        Color? customRemaining = null;

        if (model.FollowAccentColor)
        {
            var theme = ReadAppTheme();
            if (theme is { IsColorful: true })
            {
                // Colorful theme: Apple Fitness vibrant green / red pair (matches v4.14.0).
                passed = WidgetHelper.FullColorAccentGreen(isDark);
                current = isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55");
            }
            else
            {
                // Solid / monochrome themes: follow the user's accent color, fall back to violet.
                passed = TryParseColor(theme?.AccentColor, Color.Parse("#7B61FF"));
                current = TryParseColor(model.CurrentColorHex, Color.Parse("#FF2A85"));
            }

            if (model.ColorTheme == TimeProgressColorTheme.Custom || model.UseCustomRemainingColor)
                customRemaining = ApplyRemainingOpacity(TryParseColor(
                    model.RemainingColorHex,
                    isDark ? Color.Parse("#48484A") : Color.Parse("#D1D1D6")));

            return (passed, current, customRemaining);
        }

        switch (model.ColorTheme)
        {
            case TimeProgressColorTheme.Ocean:
                passed = isDark ? Color.Parse("#0A84FF") : Color.Parse("#007AFF");
                current = isDark ? Color.Parse("#64D2FF") : Color.Parse("#32ADE6");
                break;
            case TimeProgressColorTheme.Sunset:
                passed = isDark ? Color.Parse("#FF9F0A") : Color.Parse("#FF9500");
                current = isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55");
                break;
            case TimeProgressColorTheme.Lavender:
                passed = isDark ? Color.Parse("#BF5AF2") : Color.Parse("#AF52DE");
                current = isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55");
                break;
            case TimeProgressColorTheme.Mint:
                passed = isDark ? Color.Parse("#66D4CF") : Color.Parse("#00C7BE");
                current = isDark ? Color.Parse("#30D158") : Color.Parse("#34C759");
                break;
            case TimeProgressColorTheme.Rose:
                passed = isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55");
                current = isDark ? Color.Parse("#FFD60A") : Color.Parse("#FF9500");
                break;
            case TimeProgressColorTheme.Custom:
                passed = TryParseColor(model.PassedColorHex, WidgetHelper.FullColorAccentGreen(isDark));
                current = TryParseColor(model.CurrentColorHex, isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55"));
                customRemaining = ApplyRemainingOpacity(TryParseColor(
                    model.RemainingColorHex,
                    isDark ? Color.Parse("#48484A") : Color.Parse("#D1D1D6")));
                break;
            default:
                passed = WidgetHelper.FullColorAccentGreen(isDark);
                current = isDark ? Color.Parse("#FF375F") : Color.Parse("#FF2D55");
                break;
        }

        return (passed, current, customRemaining);
    }

    private static DeskCanvas.Core.Models.Settings.Theme? ReadAppTheme()
    {
        try
        {
            var provider = DeskCanvas.App.Services?.GetService(typeof(IAppSettingsProvider)) as IAppSettingsProvider;
            var settings = provider?.Get();
            return settings?.Theme;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Applies <see cref="TimeProgressModel.RemainingOpacityPercent"/> (0–100%) multiplicatively to the color's alpha.</summary>
    private Color ApplyRemainingOpacity(Color color)
    {
        var percent = Math.Clamp(model.RemainingOpacityPercent, 0, 100);
        var alpha = (byte)Math.Clamp((int)Math.Round(color.A * (percent / 100.0)), 0, 255);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }

    private static Color TryParseColor(string? hex, Color fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var parsed))
            return parsed;
        return fallback;
    }

    private Palette ResolvePalette(VisualMode mode, bool isDark)
    {
        var (passed, current, customRemaining) = ResolveConfiguredColors(isDark);

        if (mode == VisualMode.FullColor)
        {
            var remaining = customRemaining
                ?? (isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0));
            return new Palette(
                PrimaryText: WidgetHelper.FullColorPrimaryInk(isDark),
                SecondaryText: WidgetHelper.FullColorSecondaryInk(isDark),
                TertiaryText: WidgetHelper.FullColorTertiaryInk(isDark),
                SurfaceElevated: WidgetHelper.FullColorCardSurfaceElevated(isDark),
                SurfaceBorder: isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0),
                TrackBg: WidgetHelper.FullColorTrack(isDark),
                PassedDot: passed,
                CurrentDot: current,
                RemainingDot: remaining,
                AccentBadgeBg: WidgetHelper.WithAlpha(passed, isDark ? 0.20 : 0.14),
                AccentBadgeFg: passed);
        }

        var ink = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, isDark ? Colors.White : Color.Parse("#1C1C1E"));

        if (model.ApplyColorInGlass)
        {
            return new Palette(
                PrimaryText: ink,
                SecondaryText: WidgetHelper.WithAlpha(ink, 0.72),
                TertiaryText: WidgetHelper.WithAlpha(ink, 0.50),
                SurfaceElevated: WidgetHelper.WithAlpha(ink, isDark ? 0.10 : 0.08),
                SurfaceBorder: WidgetHelper.WithAlpha(ink, 0.16),
                TrackBg: WidgetHelper.WithAlpha(ink, 0.18),
                PassedDot: WidgetHelper.WithAlpha(passed, 0.92),
                CurrentDot: current,
                RemainingDot: customRemaining.HasValue
                    ? customRemaining.Value
                    : WidgetHelper.WithAlpha(ink, 0.20),
                AccentBadgeBg: WidgetHelper.WithAlpha(passed, 0.22),
                AccentBadgeFg: passed);
        }

        return new Palette(
            PrimaryText: ink,
            SecondaryText: WidgetHelper.WithAlpha(ink, 0.72),
            TertiaryText: WidgetHelper.WithAlpha(ink, 0.50),
            SurfaceElevated: WidgetHelper.WithAlpha(ink, isDark ? 0.10 : 0.08),
            SurfaceBorder: WidgetHelper.WithAlpha(ink, 0.16),
            TrackBg: WidgetHelper.WithAlpha(ink, 0.18),
            PassedDot: WidgetHelper.WithAlpha(ink, 0.88),
            CurrentDot: ink,
            RemainingDot: WidgetHelper.WithAlpha(ink, 0.20),
            AccentBadgeBg: WidgetHelper.WithAlpha(ink, 0.14),
            AccentBadgeFg: ink);
    }

    private void RenderSmall2x2(DrawingContext context, double w, double h, double cardRadius, Palette p)
    {
        var pad = Math.Clamp(w * 0.085, 12, 18);
        var topY = pad;

        if (model.ShowHeader)
        {
            var titleFt = MakeText(snapshot.Title, Math.Clamp(w * 0.082, 12.5, 15.5), FontWeight.SemiBold, p.PrimaryText);
            context.DrawText(titleFt, new Point(pad, topY));

            if (model.ShowPercentage)
            {
                var pctFt = MakeText(snapshot.PercentageText, Math.Clamp(w * 0.078, 12, 14.5), FontWeight.SemiBold, p.PassedDot);
                context.DrawText(pctFt, new Point(w - pad - pctFt.Width, topY + (titleFt.Height - pctFt.Height) * 0.5));
            }

            topY += titleFt.Height + 8;
        }

        double footerH = 0;
        if (model.ShowCount)
        {
            var countFt = MakeText(snapshot.CountText, Math.Clamp(w * 0.064, 10, 12), FontWeight.Medium, p.SecondaryText);
            footerH = countFt.Height + 6;
            var footerY = h - pad - countFt.Height;
            context.DrawText(countFt, new Point(pad, footerY));

            var remFt = MakeText(snapshot.RemainingSummary, Math.Clamp(w * 0.060, 9.5, 11.5), FontWeight.Normal, p.TertiaryText);
            if (countFt.Width + remFt.Width + 10 <= w - pad * 2)
                context.DrawText(remFt, new Point(w - pad - remFt.Width, footerY + (countFt.Height - remFt.Height) * 0.5));
        }

        var matrixContainer = new Rect(pad, topY, w - pad * 2, Math.Max(20, h - pad - footerH - topY));
        var innerRadius = Math.Max(8, cardRadius - pad * 0.65);
        context.DrawRectangle(
            new SolidColorBrush(p.SurfaceElevated),
            new Pen(new SolidColorBrush(p.SurfaceBorder), 0.75),
            matrixContainer,
            innerRadius, innerRadius);

        var innerPad = Math.Clamp(w * 0.045, 7, 11);
        var matrixRect = matrixContainer.Deflate(innerPad);
        DrawDotMatrix(context, matrixRect, p);
    }

    private void RenderMedium4x2(DrawingContext context, double w, double h, double cardRadius, Palette p)
    {
        var pad = Math.Clamp(h * 0.095, 14, 20);
        var leftW = Math.Clamp(w * 0.36, 118, 165);
        var gap = Math.Clamp(w * 0.032, 10, 16);

        // Left column: macOS Fitness / Screen Time metric hero
        var leftX = pad;
        var cursorY = pad;

        if (model.ShowHeader)
        {
            var badgeText = MakeText(snapshot.ModeBadge, Math.Clamp(h * 0.066, 10.5, 12), FontWeight.SemiBold, p.AccentBadgeFg);
            var pillW = Math.Min(leftW, badgeText.Width + 14);
            var pillH = badgeText.Height + 6;
            context.DrawRectangle(
                new SolidColorBrush(p.AccentBadgeBg),
                null,
                new Rect(leftX, cursorY, pillW, pillH),
                pillH * 0.5, pillH * 0.5);
            context.DrawText(badgeText, new Point(leftX + (pillW - badgeText.Width) * 0.5, cursorY + 3));
            cursorY += pillH + 8;

            var titleFt = MakeText(snapshot.Title, Math.Clamp(h * 0.095, 14, 18), FontWeight.SemiBold, p.PrimaryText, maxWidth: leftW);
            context.DrawText(titleFt, new Point(leftX, cursorY));
            cursorY += titleFt.Height + 4;
        }

        // Hero percentage + capsule progress bar
        var barH = 5.0;
        var bottomY = h - pad;

        if (model.ShowCount)
        {
            var countFt = MakeText(snapshot.CountText, Math.Clamp(h * 0.072, 11, 13), FontWeight.Medium, p.SecondaryText, maxWidth: leftW);
            var remFt = MakeText(snapshot.RemainingSummary, Math.Clamp(h * 0.064, 10, 11.5), FontWeight.Normal, p.TertiaryText, maxWidth: leftW);
            bottomY -= remFt.Height;
            context.DrawText(remFt, new Point(leftX, bottomY));
            bottomY -= countFt.Height + 2;
            context.DrawText(countFt, new Point(leftX, bottomY));
            bottomY -= 8;
        }

        // Progress bar sits just above count block
        var barRect = new Rect(leftX, bottomY - barH, leftW, barH);
        DrawCapsuleBar(context, barRect, snapshot.Fraction, p.TrackBg, p.PassedDot);
        bottomY -= barH + 6;

        if (model.ShowPercentage)
        {
            var heroSize = Math.Clamp(h * 0.21, 24, 34);
            var pctFt = MakeText(snapshot.PercentageText, heroSize, FontWeight.Bold, p.PrimaryText, maxWidth: leftW);
            var pctY = Math.Max(cursorY, bottomY - pctFt.Height);
            context.DrawText(pctFt, new Point(leftX, pctY));
        }

        // Right column: elevated macOS inner card framing the dot matrix
        var rightX = leftX + leftW + gap;
        var rightW = Math.Max(40, w - pad - rightX);
        var container = new Rect(rightX, pad, rightW, h - pad * 2);
        var innerRadius = Math.Max(10, cardRadius - pad * 0.55);
        context.DrawRectangle(
            new SolidColorBrush(p.SurfaceElevated),
            new Pen(new SolidColorBrush(p.SurfaceBorder), 0.75),
            container,
            innerRadius, innerRadius);

        var matrixPad = Math.Clamp(h * 0.06, 9, 14);
        DrawDotMatrix(context, container.Deflate(matrixPad), p);
    }

    private void RenderLarge4x4(DrawingContext context, double w, double h, double cardRadius, Palette p)
    {
        var pad = Math.Clamp(w * 0.055, 16, 24);
        var topY = pad;

        if (model.ShowHeader || model.ShowPercentage)
        {
            double headerH = 0;
            if (model.ShowHeader)
            {
                var badgeText = MakeText(snapshot.ModeBadge, 11.5, FontWeight.SemiBold, p.AccentBadgeFg);
                var pillW = badgeText.Width + 14;
                var pillH = badgeText.Height + 5;
                context.DrawRectangle(
                    new SolidColorBrush(p.AccentBadgeBg),
                    null,
                    new Rect(pad, topY, pillW, pillH),
                    pillH * 0.5, pillH * 0.5);
                context.DrawText(badgeText, new Point(pad + 7, topY + 2.5));

                var titleFt = MakeText(snapshot.Title, Math.Clamp(w * 0.062, 18, 24), FontWeight.Bold, p.PrimaryText);
                context.DrawText(titleFt, new Point(pad, topY + pillH + 5));
                headerH = pillH + 5 + titleFt.Height;
            }

            if (model.ShowPercentage)
            {
                var pctFt = MakeText(snapshot.PercentageText, Math.Clamp(w * 0.092, 26, 36), FontWeight.Bold, p.PrimaryText);
                var pctY = topY + Math.Max(0, (headerH - pctFt.Height) * 0.5);
                context.DrawText(pctFt, new Point(w - pad - pctFt.Width, pctY));
                headerH = Math.Max(headerH, pctFt.Height);
            }

            topY += headerH + 10;
        }

        // Sleek macOS capsule progress bar
        var barH = 7.0;
        DrawCapsuleBar(context, new Rect(pad, topY, w - pad * 2, barH), snapshot.Fraction, p.TrackBg, p.PassedDot);
        topY += barH + 12;

        // Footer legend & remaining summary
        var legendFontSize = Math.Clamp(w * 0.032, 11, 12.5);
        var footerH = legendFontSize + 10;
        var footerY = h - pad - legendFontSize - 2;

        var legendX = pad;
        legendX = DrawLegendItem(context, legendX, footerY, p.PassedDot, IsZh ? "已过" : "Passed", legendFontSize, p.SecondaryText) + 12;
        legendX = DrawLegendItem(context, legendX, footerY, p.CurrentDot, IsZh ? "当前" : "Now", legendFontSize, p.SecondaryText) + 12;
        DrawLegendItem(context, legendX, footerY, p.RemainingDot, IsZh ? "剩余" : "Left", legendFontSize, p.SecondaryText);

        if (model.ShowCount)
        {
            var rightText = $"{snapshot.CountText} · {snapshot.RemainingSummary}";
            var rightFt = MakeText(rightText, legendFontSize, FontWeight.Medium, p.TertiaryText);
            context.DrawText(rightFt, new Point(w - pad - rightFt.Width, footerY));
        }

        // Elevated dot-matrix stage
        var stageRect = new Rect(pad, topY, w - pad * 2, Math.Max(40, h - pad - footerH - topY));
        var innerRadius = Math.Max(12, cardRadius - pad * 0.5);
        context.DrawRectangle(
            new SolidColorBrush(p.SurfaceElevated),
            new Pen(new SolidColorBrush(p.SurfaceBorder), 0.75),
            stageRect,
            innerRadius, innerRadius);

        var stagePad = Math.Clamp(w * 0.035, 11, 16);
        DrawDotMatrix(context, stageRect.Deflate(stagePad), p);
    }

    private static double DrawLegendItem(DrawingContext ctx, double x, double y, Color dotColor, string label, double fontSize, Color textColor)
    {
        var ft = MakeText(label, fontSize, FontWeight.Medium, textColor);
        var r = 3.5;
        ctx.DrawEllipse(new SolidColorBrush(dotColor), null, new Point(x + r, y + ft.Height * 0.5), r, r);
        ctx.DrawText(ft, new Point(x + r * 2 + 5, y));
        return x + r * 2 + 5 + ft.Width;
    }

    private static void DrawCapsuleBar(DrawingContext ctx, Rect rect, double fraction, Color trackColor, Color fillColor)
    {
        var r = rect.Height * 0.5;
        ctx.DrawRectangle(new SolidColorBrush(trackColor), null, rect, r, r);

        var clamped = Math.Clamp(fraction, 0.0, 1.0);
        if (clamped > 0.001)
        {
            var fillW = Math.Max(rect.Height, rect.Width * clamped);
            fillW = Math.Min(rect.Width, fillW);
            ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new Rect(rect.X, rect.Y, fillW, rect.Height), r, r);
        }
    }

    private void DrawDotMatrix(DrawingContext context, Rect area, Palette p)
    {
        var total = snapshot.TotalDots;
        if (total <= 0)
        {
            if (area.Width > 20 && area.Height > 16 && !string.IsNullOrWhiteSpace(snapshot.CountText))
            {
                var hintFt = new FormattedText(
                    snapshot.CountText,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                    Math.Clamp(area.Height * 0.14, 11.0, 14.0),
                    new SolidColorBrush(p.SecondaryText));
                context.DrawText(
                    hintFt,
                    new Point(area.X + (area.Width - hintFt.Width) * 0.5, area.Y + (area.Height - hintFt.Height) * 0.5));
            }
            return;
        }
        if (area.Width <= 4 || area.Height <= 4)
            return;

        var (cols, rows, cellSize, offsetX, offsetY) = ComputeMatrixLayout(area, total, snapshot.PreferredColumns);
        lastMatrixRect = area;
        lastCols = cols;
        lastRows = rows;
        lastCellSize = cellSize;
        lastOffsetX = offsetX;
        lastOffsetY = offsetY;

        if (cellSize <= 0) return;

        var radius = Math.Max(1.0, (cellSize * 0.5) * 0.72);
        var passedBrush = new SolidColorBrush(p.PassedDot);
        var currentBrush = new SolidColorBrush(p.CurrentDot);
        var remainingBrush = new SolidColorBrush(p.RemainingDot);
        var haloBrush = new SolidColorBrush(WidgetHelper.WithAlpha(p.CurrentDot, 0.28));
        var hoverPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(p.PrimaryText, 0.75)), 1.2);

        var passed = snapshot.PassedDots;
        var hasCurrent = snapshot.HasCurrentDot;
        var shape = model.DotShape;

        for (var i = 0; i < total; i++)
        {
            var col = i % cols;
            var row = i / cols;
            var cx = offsetX + (col + 0.5) * cellSize;
            var cy = offsetY + (row + 0.5) * cellSize;

            var isCurrent = hasCurrent && i == passed;
            var isHovered = hoveredDotIndex == i;
            var fill = i < passed ? passedBrush : isCurrent ? currentBrush : remainingBrush;
            var drawRadius = isHovered ? Math.Min(cellSize * 0.46, radius * 1.18) : radius;

            if (isCurrent)
            {
                var haloR = Math.Min(cellSize * 0.52, drawRadius * 1.48);
                if (shape == DotShape.Circle)
                    context.DrawEllipse(haloBrush, null, new Point(cx, cy), haloR, haloR);
                else if (shape == DotShape.Squircle)
                {
                    var haloRect = new Rect(cx - haloR, cy - haloR, haloR * 2, haloR * 2);
                    var haloGeo = WidgetHelper.CreateContinuousSquircle(haloRect, haloR * 0.66, 0.6);
                    context.DrawGeometry(haloBrush, null, haloGeo);
                }
                else
                {
                    var corner = shape == DotShape.Square ? 1.0 : haloR * 0.45;
                    context.DrawRectangle(haloBrush, null, new Rect(cx - haloR, cy - haloR, haloR * 2, haloR * 2), corner, corner);
                }
            }

            if (shape == DotShape.Circle)
            {
                context.DrawEllipse(fill, isHovered ? hoverPen : null, new Point(cx, cy), drawRadius, drawRadius);
            }
            else if (shape == DotShape.Squircle)
            {
                // Apple-style continuous-curvature superellipse dot.
                var rect = new Rect(cx - drawRadius, cy - drawRadius, drawRadius * 2, drawRadius * 2);
                var geo = WidgetHelper.CreateContinuousSquircle(rect, drawRadius * 0.66, 0.6);
                context.DrawGeometry(fill, isHovered ? hoverPen : null, geo);
            }
            else
            {
                var corner = shape == DotShape.Square ? Math.Min(1.5, drawRadius * 0.2) : drawRadius * 0.46;
                var rect = new Rect(cx - drawRadius, cy - drawRadius, drawRadius * 2, drawRadius * 2);
                context.DrawRectangle(fill, isHovered ? hoverPen : null, rect, corner, corner);
            }
        }
    }

    private static (int Cols, int Rows, double CellSize, double OffsetX, double OffsetY) ComputeMatrixLayout(Rect area, int total, int preferredCols)
    {
        var bestCols = 1;
        var bestRows = total;
        var bestSide = 0.0;

        if (preferredCols > 0)
        {
            bestCols = preferredCols;
            bestRows = (int)Math.Ceiling((double)total / bestCols);
            bestSide = Math.Min(area.Width / bestCols, area.Height / bestRows);
        }
        else
        {
            for (var c = 1; c <= total; c++)
            {
                var r = (int)Math.Ceiling((double)total / c);
                var side = Math.Min(area.Width / c, area.Height / r);
                if (side > bestSide)
                {
                    bestSide = side;
                    bestCols = c;
                    bestRows = r;
                }
            }
        }

        var gridW = bestCols * bestSide;
        var gridH = bestRows * bestSide;
        var ox = area.X + Math.Max(0, (area.Width - gridW) * 0.5);
        var oy = area.Y + Math.Max(0, (area.Height - gridH) * 0.5);
        return (bestCols, bestRows, bestSide, ox, oy);
    }

    private static FormattedText MakeText(string text, double size, FontWeight weight, Color color, double maxWidth = 0)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            new SolidColorBrush(color));
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }

    private static ProgressSnapshot ComputeSnapshot(TimeProgressModel m, DateTime now)
    {
        return m.Mode switch
        {
            TimeProgressMode.Month => ComputeMonth(m, now),
            TimeProgressMode.Week => ComputeWeek(m, now),
            TimeProgressMode.Day => ComputeDay(m, now),
            TimeProgressMode.Life => ComputeLife(m, now),
            _ => ComputeYear(m, now),
        };
    }

    private static ProgressSnapshot ComputeYear(TimeProgressModel m, DateTime now)
    {
        var total = DateTime.IsLeapYear(now.Year) ? 366 : 365;
        var current = now.DayOfYear;
        var passed = current - 1;
        var remaining = Math.Max(0, total - current);
        var frac = (double)current / total;
        var zh = IsZh;

        return new ProgressSnapshot(
            Title: !string.IsNullOrWhiteSpace(m.CustomTitle) ? m.CustomTitle! : (zh ? $"{now.Year} 年" : now.Year.ToString()),
            ModeBadge: zh ? "今年进度" : "Year",
            CountText: zh ? $"{current} / {total} 天" : $"{current} / {total} d",
            RemainingSummary: zh ? $"余 {remaining} 天" : $"{remaining}d left",
            Fraction: frac,
            PercentageText: $"{frac * 100.0:F1}%",
            TotalDots: total,
            PassedDots: passed,
            HasCurrentDot: true,
            PreferredColumns: 0,
            TooltipFunc: idx =>
            {
                var dt = new DateTime(now.Year, 1, 1).AddDays(idx);
                if (zh)
                {
                    var st = idx < passed ? "已过" : idx == passed ? "今天" : "未到";
                    return $"第 {idx + 1} 天 · {dt:M月d日} ({st})";
                }
                var stEn = idx < passed ? "Passed" : idx == passed ? "Today" : "Upcoming";
                return $"Day {idx + 1} · {dt:MMM d} ({stEn})";
            });
    }

    private static ProgressSnapshot ComputeMonth(TimeProgressModel m, DateTime now)
    {
        var total = DateTime.DaysInMonth(now.Year, now.Month);
        var current = now.Day;
        var passed = current - 1;
        var remaining = Math.Max(0, total - current);
        var frac = (double)current / total;
        var zh = IsZh;

        return new ProgressSnapshot(
            Title: !string.IsNullOrWhiteSpace(m.CustomTitle) ? m.CustomTitle! : (zh ? $"{now.Year}年{now.Month}月" : now.ToString("MMM yyyy", CultureInfo.CurrentUICulture)),
            ModeBadge: zh ? "本月进度" : "Month",
            CountText: zh ? $"{current} / {total} 天" : $"{current} / {total} d",
            RemainingSummary: zh ? $"余 {remaining} 天" : $"{remaining}d left",
            Fraction: frac,
            PercentageText: $"{frac * 100.0:F1}%",
            TotalDots: total,
            PassedDots: passed,
            HasCurrentDot: true,
            PreferredColumns: 7,
            TooltipFunc: idx =>
            {
                var dt = new DateTime(now.Year, now.Month, idx + 1);
                var st = zh
                    ? (idx < passed ? "已过" : idx == passed ? "今天" : "未到")
                    : (idx < passed ? "Passed" : idx == passed ? "Today" : "Upcoming");
                return zh ? $"{dt:M月d日} · 星期{DayName(dt.DayOfWeek)} ({st})" : $"{dt:MMM d} · {DayName(dt.DayOfWeek)} ({st})";
            });
    }

    private static ProgressSnapshot ComputeWeek(TimeProgressModel m, DateTime now)
    {
        var idxToday = (int)now.DayOfWeek == 0 ? 6 : (int)now.DayOfWeek - 1;
        var current = idxToday + 1;
        var remaining = 7 - current;
        var frac = current / 7.0;
        var zh = IsZh;
        var weekNum = CultureInfo.CurrentUICulture.Calendar.GetWeekOfYear(now, CalendarWeekRule.FirstDay, DayOfWeek.Monday);
        var weekStart = now.Date.AddDays(-idxToday);

        return new ProgressSnapshot(
            Title: !string.IsNullOrWhiteSpace(m.CustomTitle) ? m.CustomTitle! : (zh ? $"第 {weekNum} 周" : $"Week {weekNum}"),
            ModeBadge: zh ? "本周进度" : "Week",
            CountText: zh ? $"{current} / 7 天" : $"{current} / 7 d",
            RemainingSummary: zh ? $"余 {remaining} 天" : $"{remaining}d left",
            Fraction: frac,
            PercentageText: $"{frac * 100.0:F1}%",
            TotalDots: 7,
            PassedDots: idxToday,
            HasCurrentDot: true,
            PreferredColumns: 7,
            TooltipFunc: idx =>
            {
                var dt = weekStart.AddDays(idx);
                var st = zh
                    ? (idx < idxToday ? "已过" : idx == idxToday ? "今天" : "未到")
                    : (idx < idxToday ? "Passed" : idx == idxToday ? "Today" : "Upcoming");
                return zh ? $"星期{DayName(dt.DayOfWeek)} · {dt:M月d日} ({st})" : $"{DayName(dt.DayOfWeek)} · {dt:MMM d} ({st})";
            });
    }

    private static ProgressSnapshot ComputeDay(TimeProgressModel m, DateTime now)
    {
        var (total, stepMinutes, prefCol) = m.DayGranularity switch
        {
            DayGranularity.Minutes15 => (96, 15, 12),
            DayGranularity.Minutes30 => (48, 30, 8),
            DayGranularity.Hour1 => (24, 60, 6),
            DayGranularity.Minutes5 => (288, 5, 24),
            _ => (144, 10, 12),
        };

        var curMin = now.Hour * 60 + now.Minute;
        var slot = Math.Min(curMin / stepMinutes, total - 1);
        var remMin = Math.Max(0, 1440 - curMin);
        var remH = remMin / 60;
        var remM = remMin % 60;
        var frac = (double)(slot + 1) / total;
        var zh = IsZh;

        return new ProgressSnapshot(
            Title: !string.IsNullOrWhiteSpace(m.CustomTitle) ? m.CustomTitle! : (zh ? $"{now:M月d日} 周{DayName(now.DayOfWeek)}" : $"{now:MMM d} {DayName(now.DayOfWeek)}"),
            ModeBadge: zh ? "今日进度" : "Today",
            CountText: $"{slot + 1} / {total}",
            RemainingSummary: zh ? $"余 {remH}时{remM:D2}分" : $"{remH}h {remM:D2}m left",
            Fraction: frac,
            PercentageText: $"{frac * 100.0:F1}%",
            TotalDots: total,
            PassedDots: slot,
            HasCurrentDot: true,
            PreferredColumns: prefCol,
            TooltipFunc: idx =>
            {
                var s = idx * stepMinutes;
                var e = (idx + 1) * stepMinutes;
                var st = idx < slot ? (zh ? "已过" : "Passed") : idx == slot ? (zh ? "当前" : "Now") : (zh ? "未到" : "Upcoming");
                return $"{s / 60:D2}:{s % 60:D2} ~ {e / 60:D2}:{e % 60:D2} ({st})";
            });
    }

    private static ProgressSnapshot ComputeLife(TimeProgressModel m, DateTime now)
    {
        var expectancy = Math.Clamp(m.LifeExpectancyYears, 10, 150);
        var total = expectancy * 12;
        var zh = IsZh;
        var title = !string.IsNullOrWhiteSpace(m.CustomTitle) ? m.CustomTitle! : (zh ? "人生进度" : "Life Progress");

        if (string.IsNullOrWhiteSpace(m.BirthDate) || !DateTime.TryParse(m.BirthDate, out var birth))
        {
            return new ProgressSnapshot(
                Title: title,
                ModeBadge: zh ? "人生进度" : "Life",
                CountText: zh ? "请设置出生日期" : "Set birth date",
                RemainingSummary: zh ? "未设置" : "Not set",
                Fraction: 0.0,
                PercentageText: "--",
                TotalDots: 0,
                PassedDots: 0,
                HasCurrentDot: false,
                PreferredColumns: 0,
                TooltipFunc: _ => string.Empty);
        }

        var passed = Math.Clamp((now.Year - birth.Year) * 12 + now.Month - birth.Month, 0, total);
        var remainingYears = Math.Max(0, (total - passed) / 12);
        var frac = (double)passed / total;

        return new ProgressSnapshot(
            Title: title,
            ModeBadge: zh ? "人生进度" : "Life",
            CountText: zh ? $"{passed} / {total} 月" : $"{passed} / {total} mo",
            RemainingSummary: zh ? $"余约 {remainingYears} 年" : $"~{remainingYears}y left",
            Fraction: frac,
            PercentageText: $"{frac * 100.0:F1}%",
            TotalDots: total,
            PassedDots: passed,
            HasCurrentDot: passed < total,
            PreferredColumns: 0,
            TooltipFunc: idx =>
            {
                var y = idx / 12;
                var mo = idx % 12 + 1;
                if (zh)
                {
                    var st = idx < passed ? "已度过" : idx == passed ? "此刻" : "未来";
                    return $"{y} 岁 {mo} 个月 ({st})";
                }
                var stEn = idx < passed ? "Passed" : idx == passed ? "Now" : "Future";
                return $"{y}y {mo}m ({stEn})";
            });
    }

    private static string DayName(DayOfWeek d) => IsZh
        ? d switch
        {
            DayOfWeek.Monday => "一",
            DayOfWeek.Tuesday => "二",
            DayOfWeek.Wednesday => "三",
            DayOfWeek.Thursday => "四",
            DayOfWeek.Friday => "五",
            DayOfWeek.Saturday => "六",
            _ => "日",
        }
        : d switch
        {
            DayOfWeek.Monday => "Mon",
            DayOfWeek.Tuesday => "Tue",
            DayOfWeek.Wednesday => "Wed",
            DayOfWeek.Thursday => "Thu",
            DayOfWeek.Friday => "Fri",
            DayOfWeek.Saturday => "Sat",
            _ => "Sun",
        };
}
