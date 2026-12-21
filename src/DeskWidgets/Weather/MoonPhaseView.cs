using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// macOS 27 Moon Phase widget (月相) supporting 5 discrete layouts:
/// 2×2 (hero moon + phase name),
/// 4×2 (left moon + divider + right 3 stacked metrics),
/// 4×4 (top moon + phase name + 3-column metrics + 2-week lunar calendar),
/// 8×4 (wide landscape: left hero moon &amp; metrics, right full-month lunar calendar),
/// 4×8 (tall portrait: top hero moon &amp; metrics, bottom full-month lunar calendar).
/// </summary>
public sealed class MoonPhaseView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
        (8, 4),
        (4, 8),
    ];

    private static readonly string[] WeekdayHeaders = ["日", "一", "二", "三", "四", "五", "六"];
    private static readonly string[] WeekdayNames = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private WeatherModel model;
    private WeatherSnapshot snapshot;
    private readonly DispatcherTimer refreshTimer;
    private CancellationTokenSource? fetchCts;
    private bool disposed;

    public MoonPhaseView() : this(new WeatherModel()) { }

    public MoonPhaseView(WeatherModel model)
    {
        this.model = model ?? new WeatherModel();
        var initialCity = !string.IsNullOrWhiteSpace(this.model.CityName)
            ? this.model.CityName
            : (WeatherService.ReadHostDefaultRegion()?.Name ?? "当前位置");
        snapshot = WeatherService.CreateFallbackSnapshot(initialCity);

        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        refreshTimer.Tick += (_, _) => InvalidateVisual();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        refreshTimer.Start();
        _ = FetchLocationAsync();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        refreshTimer.Stop();
        fetchCts?.Cancel();
    }

    public void Refresh(WidgetLayout layout)
    {
        if (layout.Settings is { ValueKind: System.Text.Json.JsonValueKind.Object } raw)
        {
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<WeatherModel>(
                    raw.GetRawText(),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (parsed != null) model = parsed;
            }
            catch { }
        }
        _ = FetchLocationAsync();
        InvalidateVisual();
    }

    private async Task FetchLocationAsync()
    {
        fetchCts?.Cancel();
        fetchCts = new CancellationTokenSource();
        var ct = fetchCts.Token;
        try
        {
            var data = await WeatherService.FetchAsync(model, ct);
            if (!ct.IsCancellationRequested && !disposed)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    snapshot = data;
                    InvalidateVisual();
                });
            }
        }
        catch { }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        if (mode == VisualMode.FullColor)
        {
            var bg = WeatherDrawHelper.BuildMoonNightBrush();
            context.DrawRectangle(bg, null, new RoundedRect(rect, radius));
        }

        var tintColor = WidgetHelper.ResolveTintColor(this, Colors.White);
        var primaryColor = mode switch
        {
            VisualMode.FullColor => Colors.White,
            VisualMode.Tinted => tintColor,
            _ => WidgetHelper.ResolveMonoColor(this, Colors.White),
        };
        IBrush primaryBrush = new SolidColorBrush(primaryColor);
        IBrush secondaryBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.65));
        IBrush dividerBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.14));
        IBrush pillBrush = mode == VisualMode.FullColor
            ? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.16));

        var now = DateTime.Now;
        var info = MoonHelper.ComputeForDate(now, snapshot.Latitude, snapshot.Longitude);

        var aspect = w / h;
        if (aspect >= 1.45)
        {
            if (h >= 285.0 || w >= 520.0)
                Render8x4(context, w, h, now, info, mode, tintColor, primaryBrush, secondaryBrush, dividerBrush, pillBrush);
            else
                Render4x2(context, w, h, info, mode, tintColor, primaryBrush, secondaryBrush, dividerBrush);
        }
        else if (aspect <= 0.72)
        {
            Render4x8(context, w, h, now, info, mode, tintColor, primaryBrush, secondaryBrush, dividerBrush, pillBrush);
        }
        else if (Math.Max(w, h) >= 285.0)
        {
            Render4x4(context, w, h, now, info, mode, tintColor, primaryBrush, secondaryBrush, dividerBrush, pillBrush);
        }
        else
        {
            Render2x2(context, w, h, info, mode, tintColor, primaryBrush);
        }
    }

    private static void DrawMoonDisc(
        DrawingContext ctx,
        Point center,
        double diameter,
        double phase,
        VisualMode mode,
        Color tintColor)
    {
        var bmpSize = (int)Math.Clamp(Math.Round(diameter * 1.5), 24, 220);
        var bmp = MoonHelper.GetOrCreateMoonBitmap(bmpSize, phase, mode, tintColor);
        var r = diameter * 0.5;
        ctx.DrawImage(bmp, new Rect(center.X - r, center.Y - r, diameter, diameter));
    }

    private static void Render2x2(
        DrawingContext ctx,
        double w,
        double h,
        MoonPhaseInfo info,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush)
    {
        var s = Math.Min(w, h) / 170.0;
        var moonDia = Math.Min(w, h) * 0.56;
        DrawMoonDisc(ctx, new Point(w * 0.5, h * 0.42), moonDia, info.Phase, mode, tintColor);

        var nameFt = WeatherDrawHelper.MakeText(info.PhaseNameZh, 14.0 * s, FontWeight.SemiBold, primaryBrush);
        ctx.DrawText(nameFt, new Point((w - nameFt.Width) * 0.5, h - 16.0 * s - nameFt.Height));
    }

    private static void Render4x2(
        DrawingContext ctx,
        double w,
        double h,
        MoonPhaseInfo info,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush dividerBrush)
    {
        var s = h / 170.0;
        var splitX = w * 0.50;

        // Left half: moon + phase name
        var moonDia = h * 0.56;
        DrawMoonDisc(ctx, new Point(splitX * 0.5, h * 0.42), moonDia, info.Phase, mode, tintColor);
        var nameFt = WeatherDrawHelper.MakeText(info.PhaseNameZh, 14.0 * s, FontWeight.SemiBold, primaryBrush);
        ctx.DrawText(nameFt, new Point((splitX - nameFt.Width) * 0.5, h - 15.0 * s - nameFt.Height));

        // Vertical hairline divider
        ctx.DrawLine(new Pen(dividerBrush, 1.0), new Point(splitX, 16.0 * s), new Point(splitX, h - 16.0 * s));

        // Right half: 3 stacked metrics
        var rightX = splitX + 16.0 * s;
        (string Label, string Value)[] items =
        [
            ("照射范围", $"{info.IlluminationPercent}%"),
            ("月落", info.MoonsetText),
            ("月出", info.MoonriseText),
        ];

        var topY = 16.0 * s;
        var usableH = h - 32.0 * s;
        var step = usableH / items.Length;
        for (var i = 0; i < items.Length; i++)
        {
            var lblFt = WeatherDrawHelper.MakeText(items[i].Label, 11.2 * s, FontWeight.Medium, secondaryBrush);
            var valFt = WeatherDrawHelper.MakeText(items[i].Value, 14.2 * s, FontWeight.SemiBold, primaryBrush);
            var blockY = topY + i * step + (step - (lblFt.Height + valFt.Height)) * 0.5;
            ctx.DrawText(lblFt, new Point(rightX, blockY));
            ctx.DrawText(valFt, new Point(rightX, blockY + lblFt.Height - 1.0 * s));
        }
    }

    private void Render4x4(
        DrawingContext ctx,
        double w,
        double h,
        DateTime now,
        MoonPhaseInfo info,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush dividerBrush,
        IBrush pillBrush)
    {
        var s = Math.Min(w, h) / 360.0;
        var pad = 18.0 * s;

        // Hero moon at top
        var moonDia = h * 0.27;
        DrawMoonDisc(ctx, new Point(w * 0.5, pad + moonDia * 0.52), moonDia, info.Phase, mode, tintColor);

        // Phase title
        var titleFt = WeatherDrawHelper.MakeText(info.PhaseNameZh, 18.0 * s, FontWeight.Bold, primaryBrush);
        var titleY = pad + moonDia + 10.0 * s;
        ctx.DrawText(titleFt, new Point((w - titleFt.Width) * 0.5, titleY));

        // 3-column metrics strip
        var metricsY = titleY + titleFt.Height + 8.0 * s;
        var metricsH = 38.0 * s;
        DrawThreeColumnMetrics(ctx, new Rect(pad, metricsY, w - pad * 2, metricsH), info, 11.5 * s, 16.0 * s, primaryBrush, secondaryBrush, dividerBrush);

        // Date header
        var dateText = $"{now.Month}月{now.Day}日 {WeekdayNames[(int)now.DayOfWeek]}";
        var dateFt = WeatherDrawHelper.MakeText(dateText, 12.2 * s, FontWeight.SemiBold, primaryBrush);
        var dateY = metricsY + metricsH + 10.0 * s;
        ctx.DrawText(dateFt, new Point((w - dateFt.Width) * 0.5, dateY));

        // 2-week (14-day) lunar phase calendar starting from Sunday of current week
        var calTop = dateY + dateFt.Height + 6.0 * s;
        var calRect = new Rect(pad, calTop, w - pad * 2, h - calTop - pad * 0.7);
        var weekStart = now.Date.AddDays(-(int)now.DayOfWeek);
        DrawTwoWeekCalendar(ctx, calRect, weekStart, now.Date, mode, tintColor, primaryBrush, secondaryBrush, pillBrush);
    }

    private void Render8x4(
        DrawingContext ctx,
        double w,
        double h,
        DateTime now,
        MoonPhaseInfo info,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush dividerBrush,
        IBrush pillBrush)
    {
        var s = h / 360.0;
        var pad = 20.0 * s;
        var leftW = w * 0.44;

        // Left column: large hero moon + phase title + 3-column metrics
        var moonDia = Math.Min(leftW - pad * 2, h * 0.58);
        DrawMoonDisc(ctx, new Point(leftW * 0.5, pad + moonDia * 0.50), moonDia, info.Phase, mode, tintColor);

        var titleFt = WeatherDrawHelper.MakeText(info.PhaseNameZh, 17.0 * s, FontWeight.Bold, primaryBrush);
        var titleY = pad + moonDia + 10.0 * s;
        ctx.DrawText(titleFt, new Point((leftW - titleFt.Width) * 0.5, titleY));

        var metricsY = titleY + titleFt.Height + 6.0 * s;
        var metricsH = Math.Max(34.0 * s, h - metricsY - pad);
        DrawThreeColumnMetrics(ctx, new Rect(pad, metricsY, leftW - pad * 1.5, metricsH), info, 10.5 * s, 14.5 * s, primaryBrush, secondaryBrush, dividerBrush);

        // Right column: date header + full-month lunar calendar
        var rightX = leftW + 8.0 * s;
        var rightW = w - rightX - pad;
        var dateText = $"{now.Month}月{now.Day}日 {WeekdayNames[(int)now.DayOfWeek]}";
        var dateFt = WeatherDrawHelper.MakeText(dateText, 12.5 * s, FontWeight.SemiBold, primaryBrush);
        ctx.DrawText(dateFt, new Point(rightX + (rightW - dateFt.Width) * 0.5, pad * 0.85));

        var calTop = pad * 0.85 + dateFt.Height + 6.0 * s;
        var calRect = new Rect(rightX, calTop, rightW, h - calTop - pad * 0.75);
        DrawFullMonthCalendar(ctx, calRect, now.Date, mode, tintColor, primaryBrush, secondaryBrush, pillBrush);
    }

    private void Render4x8(
        DrawingContext ctx,
        double w,
        double h,
        DateTime now,
        MoonPhaseInfo info,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush dividerBrush,
        IBrush pillBrush)
    {
        var s = w / 360.0;
        var pad = 18.0 * s;

        // Top hero moon
        var moonDia = Math.Min(w * 0.78, h * 0.36);
        DrawMoonDisc(ctx, new Point(w * 0.5, pad + moonDia * 0.52), moonDia, info.Phase, mode, tintColor);

        // Phase title
        var titleFt = WeatherDrawHelper.MakeText(info.PhaseNameZh, 18.5 * s, FontWeight.Bold, primaryBrush);
        var titleY = pad + moonDia + 14.0 * s;
        ctx.DrawText(titleFt, new Point((w - titleFt.Width) * 0.5, titleY));

        // 3-column metrics
        var metricsY = titleY + titleFt.Height + 10.0 * s;
        var metricsH = 40.0 * s;
        DrawThreeColumnMetrics(ctx, new Rect(pad, metricsY, w - pad * 2, metricsH), info, 11.5 * s, 16.0 * s, primaryBrush, secondaryBrush, dividerBrush);

        // Date header
        var dateText = $"{now.Month}月{now.Day}日 {WeekdayNames[(int)now.DayOfWeek]}";
        var dateFt = WeatherDrawHelper.MakeText(dateText, 12.5 * s, FontWeight.SemiBold, primaryBrush);
        var dateY = metricsY + metricsH + 14.0 * s;
        ctx.DrawText(dateFt, new Point((w - dateFt.Width) * 0.5, dateY));

        // Full-month lunar calendar
        var calTop = dateY + dateFt.Height + 8.0 * s;
        var calRect = new Rect(pad, calTop, w - pad * 2, h - calTop - pad);
        DrawFullMonthCalendar(ctx, calRect, now.Date, mode, tintColor, primaryBrush, secondaryBrush, pillBrush);
    }

    private static void DrawThreeColumnMetrics(
        DrawingContext ctx,
        Rect area,
        MoonPhaseInfo info,
        double labelSize,
        double valSize,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush dividerBrush)
    {
        (string Label, string Value)[] cols =
        [
            ("照射范围", $"{info.IlluminationPercent}%"),
            ("月落", info.MoonsetText),
            ("月出", info.MoonriseText),
        ];

        var colW = area.Width / 3.0;
        for (var i = 0; i < 3; i++)
        {
            var cx = area.X + colW * (i + 0.5);
            var lblFt = WeatherDrawHelper.MakeText(cols[i].Label, labelSize, FontWeight.Medium, secondaryBrush);
            var valFt = WeatherDrawHelper.MakeText(cols[i].Value, valSize, FontWeight.SemiBold, primaryBrush);
            var totalH = lblFt.Height + valFt.Height;
            var y0 = area.Y + (area.Height - totalH) * 0.5;
            ctx.DrawText(lblFt, new Point(cx - lblFt.Width * 0.5, y0));
            ctx.DrawText(valFt, new Point(cx - valFt.Width * 0.5, y0 + lblFt.Height));

            if (i < 2)
            {
                var divX = area.X + colW * (i + 1);
                ctx.DrawLine(new Pen(dividerBrush, 1.0), new Point(divX, area.Y + 4), new Point(divX, area.Bottom - 4));
            }
        }
    }

    private void DrawTwoWeekCalendar(
        DrawingContext ctx,
        Rect area,
        DateTime weekStart,
        DateTime today,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush pillBrush)
    {
        var colW = area.Width / 7.0;
        var headerH = Math.Clamp(area.Height * 0.15, 14.0, 22.0);
        var hdrFont = Math.Clamp(headerH * 0.62, 9.5, 12.5);

        for (var c = 0; c < 7; c++)
        {
            var ft = WeatherDrawHelper.MakeText(WeekdayHeaders[c], hdrFont, FontWeight.SemiBold, primaryBrush);
            ctx.DrawText(ft, new Point(area.X + colW * (c + 0.5) - ft.Width * 0.5, area.Y));
        }

        var rowH = (area.Height - headerH) / 2.0;
        var dayFont = Math.Clamp(rowH * 0.21, 9.0, 12.5);
        var discDia = Math.Clamp(Math.Min(colW * 0.52, rowH * 0.44), 14.0, 26.0);

        for (var r = 0; r < 2; r++)
        {
            for (var c = 0; c < 7; c++)
            {
                var day = weekStart.AddDays(r * 7 + c);
                var cellRect = new Rect(area.X + c * colW, area.Y + headerH + r * rowH, colW, rowH);
                var isToday = day == today;

                if (isToday)
                {
                    var pill = cellRect.Deflate(new Thickness(colW * 0.08, rowH * 0.06));
                    ctx.DrawRectangle(pillBrush, null, new RoundedRect(pill, 9.0));
                }

                var dayFt = WeatherDrawHelper.MakeText(
                    $"{day.Day}日",
                    dayFont,
                    isToday ? FontWeight.Bold : FontWeight.Medium,
                    isToday ? primaryBrush : secondaryBrush);
                var dayY = cellRect.Y + rowH * 0.14;
                ctx.DrawText(dayFt, new Point(cellRect.Center.X - dayFt.Width * 0.5, dayY));

                var dayInfo = MoonHelper.ComputeForDate(day.AddHours(12), snapshot.Latitude, snapshot.Longitude);
                DrawMoonDisc(ctx, new Point(cellRect.Center.X, dayY + dayFt.Height + discDia * 0.56), discDia, dayInfo.Phase, mode, tintColor);
            }
        }
    }

    private void DrawFullMonthCalendar(
        DrawingContext ctx,
        Rect area,
        DateTime today,
        VisualMode mode,
        Color tintColor,
        IBrush primaryBrush,
        IBrush secondaryBrush,
        IBrush pillBrush)
    {
        var firstOfMonth = new DateTime(today.Year, today.Month, 1);
        var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var startCol = (int)firstOfMonth.DayOfWeek;
        var totalWeeks = (int)Math.Ceiling((startCol + daysInMonth) / 7.0);

        var colW = area.Width / 7.0;
        var headerH = Math.Clamp(area.Height * 0.085, 13.0, 20.0);
        var hdrFont = Math.Clamp(headerH * 0.65, 8.5, 11.5);

        for (var c = 0; c < 7; c++)
        {
            var ft = WeatherDrawHelper.MakeText(WeekdayHeaders[c], hdrFont, FontWeight.SemiBold, primaryBrush);
            ctx.DrawText(ft, new Point(area.X + colW * (c + 0.5) - ft.Width * 0.5, area.Y));
        }

        var rowH = (area.Height - headerH) / Math.Max(5, totalWeeks);
        var dayFont = Math.Clamp(rowH * 0.25, 7.5, 10.5);
        var discDia = Math.Clamp(Math.Min(colW * 0.48, rowH * 0.44), 11.0, 20.0);

        for (var d = 1; d <= daysInMonth; d++)
        {
            var idx = startCol + (d - 1);
            var r = idx / 7;
            var c = idx % 7;
            var cellRect = new Rect(area.X + c * colW, area.Y + headerH + r * rowH, colW, rowH);
            var date = new DateTime(today.Year, today.Month, d);
            var isToday = date == today;

            if (isToday)
            {
                var pill = cellRect.Deflate(new Thickness(colW * 0.08, rowH * 0.05));
                ctx.DrawRectangle(pillBrush, null, new RoundedRect(pill, 7.0));
            }

            var dayFt = WeatherDrawHelper.MakeText(
                $"{d}日",
                dayFont,
                isToday ? FontWeight.Bold : FontWeight.Medium,
                isToday ? primaryBrush : secondaryBrush);
            var dayY = cellRect.Y + rowH * 0.10;
            ctx.DrawText(dayFt, new Point(cellRect.Center.X - dayFt.Width * 0.5, dayY));

            var dayInfo = MoonHelper.ComputeForDate(date.AddHours(12), snapshot.Latitude, snapshot.Longitude);
            DrawMoonDisc(ctx, new Point(cellRect.Center.X, dayY + dayFt.Height + discDia * 0.54), discDia, dayInfo.Phase, mode, tintColor);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        refreshTimer.Stop();
        fetchCts?.Cancel();
        fetchCts?.Dispose();
    }
}
