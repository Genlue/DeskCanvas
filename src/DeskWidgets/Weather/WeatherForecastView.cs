using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Weather Forecast widget (天气预报, 2×2 / 4×2 / 4×4 / 4×8).
/// </summary>
public sealed class WeatherForecastView : WeatherWidgetBase
{
    private static readonly (int Columns, int Rows)[] Spans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
        (4, 8),
    ];

    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private const int HourlyVisibleColumns = 6;
    private const double HourlyGlyphSize = 18.0;
    private double hourlyScrollOffset;
    private bool hourlyDragging;
    private double hourlyDragStartX;
    private double hourlyDragStartOffset;
    private WeatherSnapshot? hourlyWidthsSnapshot;
    private double[] hourlyColumnWidths = [];

    public WeatherForecastView() : this(new WeatherModel(), null) { }
    public WeatherForecastView(WeatherModel model, IWidgetSession? session = null) : base(model, session) { }

    protected override void OnModelUpdated(WeatherModel previous, WeatherModel current, WidgetLayout layout)
    {
        base.OnModelUpdated(previous, current, layout);
        hourlyScrollOffset = 0;
        hourlyDragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!TryGetHourlyStrip(out var strip)) return;

        var pos = e.GetPosition(this);
        if (!strip.Contains(pos)) return;

        var maxScroll = GetMaxHourlyScroll(strip.Width);
        if (maxScroll <= 0.5) return;

        // Wheel down scrolls the hourly strip to the right (later hours); wheel up scrolls back.
        var step = GetHourlyPitch(strip.Width);
        if (step <= 0.5) return;
        var delta = (-e.Delta.Y + e.Delta.X) * step;
        e.Handled = true;
        if (Math.Abs(delta) < 0.01) return;

        var next = Math.Clamp(hourlyScrollOffset + delta, 0, maxScroll);
        if (Math.Abs(next - hourlyScrollOffset) > 0.25)
        {
            hourlyScrollOffset = next;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!TryGetHourlyStrip(out var strip)) return;

        var pos = e.GetPosition(this);
        if (!strip.Contains(pos)) return;
        if (GetMaxHourlyScroll(strip.Width) <= 0.5) return;

        hourlyDragging = true;
        hourlyDragStartX = pos.X;
        hourlyDragStartOffset = hourlyScrollOffset;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!hourlyDragging) return;
        if (!TryGetHourlyStrip(out var strip))
        {
            hourlyDragging = false;
            e.Pointer.Capture(null);
            return;
        }

        var dx = e.GetPosition(this).X - hourlyDragStartX;
        var next = Math.Clamp(hourlyDragStartOffset - dx, 0, GetMaxHourlyScroll(strip.Width));
        if (Math.Abs(next - hourlyScrollOffset) > 0.25)
        {
            hourlyScrollOffset = next;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!hourlyDragging) return;
        hourlyDragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        hourlyDragging = false;
    }

    private bool TryGetHourlyStrip(out Rect strip)
    {
        strip = default;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return false;
        switch (WidgetHelper.ResolveDiscreteSize(w, h))
        {
            case DiscreteSize.Medium4x2:
                strip = GetMediumHourlyStripRect(w, h);
                return true;
            case DiscreteSize.Large4x4:
            case DiscreteSize.ExtraLargePortrait4x8:
                strip = GetLargeHourlyStripRect(w, h);
                return true;
            default:
                return false;
        }
    }

    private static (double PadX, double PadY) GetMediumPadding(double w, double h) =>
        (Math.Clamp(w * 0.048, 15, 22), Math.Clamp(h * 0.08, 12, 18));

    private static (double PadX, double PadY) GetLargePadding(double w, double h) =>
        (Math.Clamp(w * 0.052, 16, 22), Math.Clamp(h * 0.04, 14, 22));

    private static Rect GetMediumHourlyStripRect(double w, double h)
    {
        var (padX, padY) = GetMediumPadding(w, h);
        var hourlyTop = padY + 66;
        var hourlyH = Math.Max(48, h - hourlyTop - padY);
        return new Rect(padX, hourlyTop, Math.Max(0, w - padX * 2), hourlyH);
    }

    private static Rect GetLargeHourlyStripRect(double w, double h)
    {
        var (padX, padY) = GetLargePadding(w, h);
        return new Rect(padX, padY + 74, Math.Max(0, w - padX * 2), 66.0);
    }

    /// <summary>
    /// Horizontal width each hourly column actually occupies (the widest of its time label,
    /// temperature and glyph). The layout uses these widths to pin the first column's left
    /// content edge to the header's left padding and the last column's right edge to its right
    /// padding instead of insetting both by half a uniform cell.
    /// </summary>
    private double[] GetHourlyColumnWidths()
    {
        if (ReferenceEquals(hourlyWidthsSnapshot, snapshot)) return hourlyColumnWidths;

        var points = snapshot.Hourly;
        var widths = new double[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            var timeW = MakeText(pt.Label, 11.5, FontWeight.Medium, Brushes.Transparent).Width;
            var tempW = MakeText($"{pt.Temp}°", 13.0, FontWeight.SemiBold, Brushes.Transparent).Width;
            widths[i] = Math.Max(Math.Max(timeW, tempW), HourlyGlyphSize);
        }
        hourlyWidthsSnapshot = snapshot;
        hourlyColumnWidths = widths;
        return widths;
    }

    private double GetHourlyPitch(double width)
    {
        var widths = GetHourlyColumnWidths();
        var n = Math.Min(HourlyVisibleColumns, widths.Length);
        if (width <= 1 || n <= 1) return 0;
        return Math.Max(1, (width - widths[0] * 0.5 - widths[n - 1] * 0.5) / (n - 1));
    }

    private double GetMaxHourlyScroll(double width)
    {
        var widths = GetHourlyColumnWidths();
        var total = widths.Length;
        if (total <= HourlyVisibleColumns || width <= 1) return 0;
        var pitch = GetHourlyPitch(width);
        if (pitch <= 0) return 0;
        // Scroll far enough for the final column's right content edge to land on the strip's
        // right edge (the header's right content edge).
        var max = widths[0] * 0.5 + (total - 1) * pitch - (width - widths[total - 1] * 0.5);
        return Math.Max(0, max);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        if (mode == VisualMode.FullColor)
        {
            var bg = size == DiscreteSize.Small2x2
                ? WeatherDrawHelper.BuildSkyBrush(snapshot.CurrentGlyph, snapshot.IsNight)
                : BuildSkyBrush(snapshot.CurrentGlyph, snapshot.IsNight);
            context.FillRectangle(bg, rect);
        }

        var primaryColor = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => Colors.White,
        };
        var primaryBrush = new SolidColorBrush(primaryColor);
        var secondaryBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, size == DiscreteSize.Small2x2 ? 0.86 : 0.72));
        var dividerPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.16)), 0.8);

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, mode, primaryColor, primaryBrush, secondaryBrush);
                break;
            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, mode, primaryColor, primaryBrush, secondaryBrush);
                break;
            case DiscreteSize.Large4x4:
                RenderLargeOrXL(context, w, h, 5, mode, primaryColor, primaryBrush, secondaryBrush, dividerPen);
                break;
            case DiscreteSize.ExtraLargePortrait4x8:
                RenderLargeOrXL(context, w, h, 8, mode, primaryColor, primaryBrush, secondaryBrush, dividerPen);
                break;
        }
    }

    private void RenderSmall2x2(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color primary, IBrush primaryBrush, IBrush secondaryBrush)
    {
        var s = Math.Min(w, h) / 170.0;
        var pad = Math.Clamp(16.0 * s, 11.0, 22.0);

        var cityFt = WeatherDrawHelper.MakeText(snapshot.CityName, 14.5 * s, FontWeight.SemiBold, primaryBrush);
        ctx.DrawText(cityFt, new Point(pad, pad));
        WeatherDrawHelper.DrawLocationArrow(
            ctx,
            new Point(pad + cityFt.Width + 4.0 * s, pad + (cityFt.Height - 9.5 * s) * 0.5),
            9.5 * s,
            primaryBrush);

        var unavail = snapshot.IsUnavailable;
        var tempFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.CurrentTemp}°", 44.0 * s, FontWeight.Light, primaryBrush);
        ctx.DrawText(tempFt, new Point(pad - 1.5 * s, pad + cityFt.Height - 3.0 * s));

        var hlTempFontSize = 18.0 * s;
        var hlLabelFontSize = 8.4 * s;
        var highValFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.TodayHigh}°", hlTempFontSize, FontWeight.Regular, primaryBrush);
        var lowValFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.TodayLow}°", hlTempFontSize, FontWeight.Regular, primaryBrush);
        var hlRowY = h - pad - highValFt.Height;

        var condFt = WeatherDrawHelper.MakeText(snapshot.ConditionText, 12.8 * s, FontWeight.Medium, primaryBrush);
        var condY = hlRowY - condFt.Height - 2.0 * s;

        var glyphSize = 17.0 * s;
        var glyphCenter = new Point(pad + glyphSize * 0.5, condY - glyphSize * 0.56);
        WeatherDrawHelper.DrawWeatherGlyph(ctx, snapshot.CurrentGlyph, glyphCenter, glyphSize, mode, primary);

        ctx.DrawText(condFt, new Point(pad, condY));

        var x = pad;
        x = DrawVerticalLabelTemp(ctx, "最", "高", highValFt, x, hlRowY, hlLabelFontSize, secondaryBrush);
        x += 8.0 * s;
        DrawVerticalLabelTemp(ctx, "最", "低", lowValFt, x, hlRowY, hlLabelFontSize, secondaryBrush);
    }

    private static double DrawVerticalLabelTemp(
        DrawingContext ctx, string topChar, string botChar,
        FormattedText valFt, double x, double y, double labelFontSize, IBrush labelBrush)
    {
        var topFt = WeatherDrawHelper.MakeText(topChar, labelFontSize, FontWeight.SemiBold, labelBrush);
        var botFt = WeatherDrawHelper.MakeText(botChar, labelFontSize, FontWeight.SemiBold, labelBrush);
        var labelTotalH = topFt.Height + botFt.Height - labelFontSize * 0.22;
        var labelStartY = y + (valFt.Height - labelTotalH) * 0.5;
        ctx.DrawText(topFt, new Point(x, labelStartY));
        ctx.DrawText(botFt, new Point(x, labelStartY + topFt.Height - labelFontSize * 0.22));

        var valX = x + Math.Max(topFt.Width, botFt.Width) + 2.5;
        ctx.DrawText(valFt, new Point(valX, y));
        return valX + valFt.Width;
    }

    private void RenderMedium4x2(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color primary, IBrush primaryBrush, IBrush secondaryBrush)
    {
        var (padX, padY) = GetMediumPadding(w, h);

        DrawWideHeader(ctx, w, padX, padY, mode, primary, primaryBrush, secondaryBrush);

        var stripRect = GetMediumHourlyStripRect(w, h);
        hourlyScrollOffset = Math.Clamp(hourlyScrollOffset, 0, GetMaxHourlyScroll(stripRect.Width));
        DrawHourlyStrip(ctx, stripRect.X, stripRect.Y, stripRect.Width, stripRect.Height, mode, primary, primaryBrush, secondaryBrush, hourlyScrollOffset);
    }

    private void RenderLargeOrXL(
        DrawingContext ctx, double w, double h, int maxDailyRows, VisualMode mode,
        Color primary, IBrush primaryBrush, IBrush secondaryBrush, IPen dividerPen)
    {
        var (padX, padY) = GetLargePadding(w, h);

        DrawWideHeader(ctx, w, padX, padY, mode, primary, primaryBrush, secondaryBrush);

        var hourlyTop = padY + 74;
        var hourlyH = 66.0;
        var hourlyW = w - padX * 2;
        hourlyScrollOffset = Math.Clamp(hourlyScrollOffset, 0, GetMaxHourlyScroll(hourlyW));
        DrawHourlyStrip(ctx, padX, hourlyTop, hourlyW, hourlyH, mode, primary, primaryBrush, secondaryBrush, hourlyScrollOffset);

        var divY = hourlyTop + hourlyH + 10;
        ctx.DrawLine(dividerPen, new Point(padX, divY), new Point(w - padX, divY));

        var listTop = divY + 10;
        var count = Math.Min(maxDailyRows, snapshot.Daily.Count);
        if (count == 0) return;

        var globalMin = snapshot.Daily.Take(count).Min(d => d.Low);
        var globalMax = snapshot.Daily.Take(count).Max(d => d.High);
        var span = Math.Max(1, globalMax - globalMin);

        var availH = Math.Max(80, h - listTop - padY);
        var rowH = availH / count;
        var barLeft = padX + 116;
        var barRight = w - padX - 36;
        var barW = Math.Max(40, barRight - barLeft);

        var trackBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? Color.FromArgb(0x36, 0x00, 0x00, 0x00)
            : WidgetHelper.WithAlpha(primary, 0.20));

        IBrush barFill = mode == VisualMode.FullColor
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#4CB8E8"), 0.0),
                    new GradientStop(Color.Parse("#65D5DF"), 1.0),
                ],
            }
            : new SolidColorBrush(WidgetHelper.WithAlpha(primary, 0.85));

        for (var i = 0; i < count; i++)
        {
            var d = snapshot.Daily[i];
            var cy = listTop + rowH * i + rowH * 0.5;

            var dayFt = MakeText(d.DayLabel, 13.0, FontWeight.SemiBold, primaryBrush);
            DrawShadowedText(ctx, dayFt, new Point(padX, cy - dayFt.Height * 0.5), mode);

            DrawWeatherGlyph(ctx, d.Glyph, new Point(padX + 58, cy), 17, mode, primary);

            var loFt = MakeText($"{d.Low}°", 12.5, FontWeight.Medium, secondaryBrush);
            DrawShadowedText(ctx, loFt, new Point(barLeft - 10 - loFt.Width, cy - loFt.Height * 0.5), mode);

            var barH = 4.5;
            var trackRect = new RoundedRect(new Rect(barLeft, cy - barH * 0.5, barW, barH), barH * 0.5);
            ctx.DrawRectangle(trackBrush, null, trackRect);

            var startFrac = (d.Low - globalMin) / (double)span;
            var endFrac = (d.High - globalMin) / (double)span;
            var segX = barLeft + startFrac * barW;
            var segW = Math.Max(barH * 1.4, (endFrac - startFrac) * barW);
            var segRect = new RoundedRect(new Rect(segX, cy - barH * 0.5, segW, barH), barH * 0.5);
            ctx.DrawRectangle(barFill, null, segRect);

            var hiFt = MakeText($"{d.High}°", 13.0, FontWeight.SemiBold, primaryBrush);
            DrawShadowedText(ctx, hiFt, new Point(w - padX - hiFt.Width, cy - hiFt.Height * 0.5), mode);
        }
    }

    private void DrawWideHeader(
        DrawingContext ctx, double w, double padX, double padY,
        VisualMode mode, Color primary, IBrush primaryBrush, IBrush secondaryBrush)
    {
        var cityFt = MakeText(snapshot.CityName, 14.0, FontWeight.SemiBold, primaryBrush);
        DrawShadowedText(ctx, cityFt, new Point(padX, padY), mode);
        DrawLocationArrow(ctx, new Point(padX + cityFt.Width + 5, padY + 4), 10.0, primaryBrush);

        var unavail = snapshot.IsUnavailable;
        var tempFt = MakeText(unavail ? "--°" : $"{snapshot.CurrentTemp}°", 42.0, FontWeight.Light, primaryBrush);
        DrawShadowedText(ctx, tempFt, new Point(padX - 2, padY + 15), mode);

        var rightX = w - padX;
        DrawWeatherGlyph(ctx, snapshot.CurrentGlyph, new Point(rightX - 11, padY + 9), 18, mode, primary);

        var condFt = MakeText(snapshot.ConditionText, 12.5, FontWeight.SemiBold, primaryBrush);
        DrawShadowedText(ctx, condFt, new Point(rightX - condFt.Width, padY + 23), mode);

        var loValFt = MakeText(unavail ? "--°" : $"{snapshot.TodayLow}°", 16.0, FontWeight.Medium, primaryBrush);
        var hiValFt = MakeText(unavail ? "--°" : $"{snapshot.TodayHigh}°", 16.0, FontWeight.Medium, primaryBrush);
        var lblZui = MakeText("最", 7.8, FontWeight.SemiBold, secondaryBrush);
        var lblDi = MakeText("低", 7.8, FontWeight.SemiBold, secondaryBrush);
        var lblGao = MakeText("高", 7.8, FontWeight.SemiBold, secondaryBrush);

        var baseY = padY + 40;
        var curX = rightX - loValFt.Width;
        DrawShadowedText(ctx, loValFt, new Point(curX, baseY), mode);

        curX -= lblZui.Width + 2;
        DrawShadowedText(ctx, lblZui, new Point(curX, baseY + 1.5), mode);
        DrawShadowedText(ctx, lblDi, new Point(curX, baseY + 10.0), mode);

        curX -= hiValFt.Width + 6;
        DrawShadowedText(ctx, hiValFt, new Point(curX, baseY), mode);

        curX -= lblZui.Width + 2;
        DrawShadowedText(ctx, lblZui, new Point(curX, baseY + 1.5), mode);
        DrawShadowedText(ctx, lblGao, new Point(curX, baseY + 10.0), mode);
    }

    private void DrawHourlyStrip(
        DrawingContext ctx, double left, double top, double width, double height,
        VisualMode mode, Color primary, IBrush primaryBrush, IBrush secondaryBrush,
        double scrollOffset = 0)
    {
        var total = snapshot.Hourly.Count;
        if (total == 0 || width <= 1) return;
        var widths = GetHourlyColumnWidths();

        // Short snapshot: spread the columns so the first column's left content edge lands on
        // the header's left padding and the last column's right edge on its right padding.
        if (total <= HourlyVisibleColumns)
        {
            if (total == 1)
            {
                DrawHourlyColumn(ctx, snapshot.Hourly[0], left + width * 0.5, top, height, mode, primary, primaryBrush, secondaryBrush);
                return;
            }

            var firstCx = left + widths[0] * 0.5;
            var lastCx = left + width - widths[total - 1] * 0.5;
            for (var i = 0; i < total; i++)
            {
                var cx = firstCx + (lastCx - firstCx) * i / (total - 1);
                DrawHourlyColumn(ctx, snapshot.Hourly[i], cx, top, height, mode, primary, primaryBrush, secondaryBrush);
            }
            return;
        }

        // Every size showing the strip (4×2 / 4×4 / 4×8) scrolls the full day horizontally:
        // six columns per viewport. The first column's left content edge is anchored to the
        // header's left padding, and the scroll range ends with the last column's right edge
        // on the header's right padding, so both ends line up with the header at rest.
        var pitch = GetHourlyPitch(width);
        if (pitch <= 0) return;
        var maxScroll = GetMaxHourlyScroll(width);
        var offset = Math.Clamp(scrollOffset, 0, maxScroll);
        var anchor = left + widths[0] * 0.5;
        using var stripClip = ctx.PushClip(new Rect(left, top - 2, width, height + 4));
        for (var i = 0; i < total; i++)
        {
            var cx = anchor + pitch * i - offset;
            if (cx < left - widths[i] * 0.5 || cx > left + width + widths[i] * 0.5) continue;
            DrawHourlyColumn(ctx, snapshot.Hourly[i], cx, top, height, mode, primary, primaryBrush, secondaryBrush);
        }
    }

    private static void DrawHourlyColumn(
        DrawingContext ctx, HourlyPoint pt, double cx, double top, double height,
        VisualMode mode, Color primary, IBrush primaryBrush, IBrush secondaryBrush)
    {
        var timeFt = MakeText(pt.Label, 11.5, FontWeight.Medium, secondaryBrush);
        var tFt = MakeText($"{pt.Temp}°", 13.0, FontWeight.SemiBold, primaryBrush);

        // Group time / glyph / temperature as one compact stack centered in the strip.
        // Previously time sat on the strip's top edge and temperature on its bottom edge, so
        // a taller 4×2 card (and the large sizes) left a big vertical gap around the icon.
        const double gap = 4.0;
        var blockH = timeFt.Height + gap + HourlyGlyphSize + gap + tFt.Height;
        var slack = Math.Max(0, height - blockH);
        // Center the stack, then nudge it slightly below the exact middle: the header weight
        // above and the card's bottom padding made the exactly-centered stack read as too high.
        var blockTop = top + slack * 0.5 + Math.Min(4.0, slack * 0.3);

        DrawShadowedText(ctx, timeFt, new Point(cx - timeFt.Width * 0.5, blockTop), mode);

        var glyphCenterY = blockTop + timeFt.Height + gap + HourlyGlyphSize * 0.5;
        DrawWeatherGlyph(ctx, pt.Glyph, new Point(cx, glyphCenterY), HourlyGlyphSize, mode, primary);

        var tempTop = blockTop + timeFt.Height + gap + HourlyGlyphSize + gap;
        DrawShadowedText(ctx, tFt, new Point(cx - tFt.Width * 0.5, tempTop), mode);
    }

    internal static IBrush BuildSkyBrush(WeatherGlyphKind glyph, bool isNight)
    {
        Color top, bottom;
        if (isNight)
        {
            top = Color.Parse("#1D2A42");
            bottom = Color.Parse("#364B6E");
        }
        else if (glyph == WeatherGlyphKind.Sunny)
        {
            top = Color.Parse("#1F62AC");
            bottom = Color.Parse("#51A3E2");
        }
        else if (glyph == WeatherGlyphKind.Rain || glyph == WeatherGlyphKind.Storm)
        {
            top = Color.Parse("#4B5768");
            bottom = Color.Parse("#3B4656");
        }
        else
        {
            top = Color.Parse("#6B7786");
            bottom = Color.Parse("#545F6E");
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(top, 0.0),
                new GradientStop(bottom, 1.0),
            ],
        };
    }

    internal static void DrawLocationArrow(DrawingContext ctx, Point origin, double size, IBrush brush)
    {
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            gc.BeginFigure(new Point(origin.X + size, origin.Y), true);
            gc.LineTo(new Point(origin.X, origin.Y + size * 0.46));
            gc.LineTo(new Point(origin.X + size * 0.48, origin.Y + size * 0.52));
            gc.LineTo(new Point(origin.X + size * 0.54, origin.Y + size));
            gc.EndFigure(true);
        }
        ctx.DrawGeometry(brush, null, g);
    }

    internal static void DrawWeatherGlyph(
        DrawingContext ctx, WeatherGlyphKind glyph, Point center, double size,
        VisualMode mode, Color monoPrimary)
    {
        var full = mode == VisualMode.FullColor;
        var sunBrush = new SolidColorBrush(full ? Color.Parse("#FFCC00") : monoPrimary);
        var cloudBrush = new SolidColorBrush(full ? Colors.White : monoPrimary);
        var rainBrush = new SolidColorBrush(full ? Color.Parse("#7ED2FF") : WidgetHelper.WithAlpha(monoPrimary, 0.8));

        switch (glyph)
        {
            case WeatherGlyphKind.Sunny:
                DrawSun(ctx, center, size * 0.28, sunBrush);
                break;

            case WeatherGlyphKind.PartlyCloudy:
                DrawSun(ctx, new Point(center.X + size * 0.16, center.Y - size * 0.14), size * 0.20, sunBrush);
                DrawCloud(ctx, new Point(center.X - size * 0.04, center.Y + size * 0.10), size * 0.85, cloudBrush);
                break;

            case WeatherGlyphKind.Sunset:
            case WeatherGlyphKind.Sunrise:
            {
                var r = size * 0.24;
                var horizonY = center.Y + size * 0.18;
                var halfSun = new StreamGeometry();
                using (var gc = halfSun.Open())
                {
                    gc.BeginFigure(new Point(center.X - r, horizonY), true);
                    gc.ArcTo(new Point(center.X + r, horizonY), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(sunBrush, null, halfSun);
                var linePen = new Pen(cloudBrush, 1.4, lineCap: PenLineCap.Round);
                ctx.DrawLine(linePen, new Point(center.X - size * 0.45, horizonY + 1.5), new Point(center.X + size * 0.45, horizonY + 1.5));
                var arrowY = center.Y - size * 0.28;
                var arrowPen = new Pen(cloudBrush, 1.3, lineCap: PenLineCap.Round);
                ctx.DrawLine(arrowPen, new Point(center.X, arrowY - 3), new Point(center.X, arrowY + 2.5));
                ctx.DrawLine(arrowPen, new Point(center.X - 2.5, arrowY), new Point(center.X, arrowY + 2.5));
                ctx.DrawLine(arrowPen, new Point(center.X + 2.5, arrowY), new Point(center.X, arrowY + 2.5));
                break;
            }

            case WeatherGlyphKind.Rain:
            case WeatherGlyphKind.Storm:
                DrawCloud(ctx, new Point(center.X, center.Y - size * 0.08), size * 0.84, cloudBrush);
                var dropPen = new Pen(rainBrush, 1.4, lineCap: PenLineCap.Round);
                for (var k = -1; k <= 1; k++)
                {
                    var dx = center.X + k * size * 0.18;
                    ctx.DrawLine(dropPen, new Point(dx, center.Y + size * 0.22), new Point(dx - 1.5, center.Y + size * 0.40));
                }
                break;

            default:
                DrawCloud(ctx, new Point(center.X, center.Y + size * 0.04), size * 0.90, cloudBrush);
                break;
        }
    }

    private static void DrawSun(DrawingContext ctx, Point c, double r, IBrush brush)
    {
        ctx.DrawEllipse(brush, null, c, r, r);
        var rayPen = new Pen(brush, Math.Max(1.1, r * 0.34), lineCap: PenLineCap.Round);
        for (var i = 0; i < 8; i++)
        {
            var rad = i * Math.PI / 4.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            ctx.DrawLine(
                rayPen,
                new Point(c.X + cos * (r * 1.42), c.Y + sin * (r * 1.42)),
                new Point(c.X + cos * (r * 1.88), c.Y + sin * (r * 1.88)));
        }
    }

    private static void DrawCloud(DrawingContext ctx, Point c, double size, IBrush brush)
    {
        var rMain = size * 0.25;
        var rLeft = size * 0.18;
        var rRight = size * 0.19;
        var baseY = c.Y + size * 0.16;

        ctx.DrawEllipse(brush, null, new Point(c.X - size * 0.20, baseY - rLeft * 0.85), rLeft, rLeft);
        ctx.DrawEllipse(brush, null, new Point(c.X + size * 0.02, baseY - rMain * 1.05), rMain, rMain);
        ctx.DrawEllipse(brush, null, new Point(c.X + size * 0.24, baseY - rRight * 0.80), rRight, rRight);
        ctx.DrawRectangle(
            brush,
            null,
            new RoundedRect(new Rect(c.X - size * 0.36, baseY - size * 0.16, size * 0.76, size * 0.20), size * 0.10));
    }

    internal static FormattedText MakeText(string text, double size, FontWeight weight, IBrush brush) =>
        new(
            text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            brush);

    private static readonly IBrush TextShadowBrush = new SolidColorBrush(Color.FromArgb(0x36, 0, 0, 0));

    internal static void DrawShadowedText(DrawingContext ctx, FormattedText ft, Point pt, VisualMode mode)
    {
        if (mode == VisualMode.FullColor)
        {
            var shadowGeo = ft.BuildGeometry(new Point(pt.X, pt.Y + 1.0));
            if (shadowGeo != null)
                ctx.DrawGeometry(TextShadowBrush, null, shadowGeo);
        }
        ctx.DrawText(ft, pt);
    }

}
