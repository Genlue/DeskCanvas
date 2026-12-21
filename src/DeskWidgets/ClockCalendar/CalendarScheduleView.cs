using System.Globalization;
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
/// macOS 27 Golden Gate 4-size Calendar Schedule / Timeline widget ("日历 · 日程", 2×2 / 4×2 / 4×4 / 4×8).
/// Backed by pluggable <see cref="CalendarEventRegistry"/> (ready for local Calendar + CalDAV sync).
/// </summary>
public sealed class CalendarScheduleView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
        (4, 8),
    ];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private readonly CalendarModel model;
    private readonly DispatcherTimer timer;
    private IReadOnlyList<CalendarEvent> events = [];
    private DateTime lastLoadedDate = DateTime.MinValue;
    private CancellationTokenSource? loadCts;
    private bool attached;
    private bool disposed;

    public CalendarScheduleView() : this(new CalendarModel()) { }

    public CalendarScheduleView(CalendarModel model)
    {
        this.model = model ?? new CalendarModel();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) =>
        {
            if (DateTime.Today != lastLoadedDate.Date)
                _ = ReloadEventsAsync();
            else
                InvalidateVisual();
        };

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (disposed || attached) return;
        attached = true;
        CalendarEventRegistry.AnyProviderChanged += OnProviderChanged;
        timer.Start();
        _ = ReloadEventsAsync();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!attached) return;
        attached = false;
        CalendarEventRegistry.AnyProviderChanged -= OnProviderChanged;
        timer.Stop();
        loadCts?.Cancel();
    }

    private void OnProviderChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed && attached) _ = ReloadEventsAsync();
        });
    }

    public void Refresh(WidgetLayout layout)
    {
        _ = ReloadEventsAsync();
        InvalidateVisual();
    }

    private async Task ReloadEventsAsync()
    {
        loadCts?.Cancel();
        loadCts = new CancellationTokenSource();
        var ct = loadCts.Token;
        var today = DateTime.Today;
        try
        {
            var list = await CalendarEventRegistry.QueryRangeAsync(today, today.AddDays(14), ct);
            if (!ct.IsCancellationRequested && !disposed)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    events = list;
                    lastLoadedDate = today;
                    InvalidateVisual();
                });
            }
        }
        catch
        {
            // Keep existing snapshot.
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var full = mode == VisualMode.FullColor;
        var ink = full ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var sec = full ? WidgetHelper.FullColorSecondaryInk(isDark) : WidgetHelper.WithAlpha(monoFg, 0.62);
        var sep = full ? (isDark ? Color.Parse("#3A3A3C") : Color.Parse("#D8D8DC")) : WidgetHelper.WithAlpha(monoFg, 0.28);
        var grid = full ? (isDark ? Color.Parse("#2C2C2E") : Color.Parse("#E5E5EA")) : WidgetHelper.WithAlpha(monoFg, 0.18);
        var red = full ? WidgetHelper.FullColorAccentRed(isDark) : monoFg;

        var now = DateTime.Now;
        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, now, full, ink, sec, sep, red);
                break;
            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, now, full, ink, sec, sep, red);
                break;
            case DiscreteSize.Large4x4:
                RenderTimeline(context, w, h, now, 5, 16, full, ink, sec, sep, grid, red);
                break;
            default:
                RenderTimeline(context, w, h, now, 9, 21, full, ink, sec, sep, grid, red);
                break;
        }
    }

    private void RenderSmall2x2(
        DrawingContext ctx, double w, double h, DateTime now,
        bool full, Color ink, Color sec, Color sep, Color red)
    {
        var pad = Math.Clamp(w * 0.088, 14, 20);
        var stampBottom = DrawDateStamp(ctx, pad, pad, now, ink, sec, sep, red);
        var todayEvents = GetEventsForDay(now.Date);

        if (todayEvents.Count == 0)
        {
            var ft = MakeText("今天无其他日程", 12.5, FontWeight.Regular, new SolidColorBrush(sec));
            ctx.DrawText(ft, new Point(pad, stampBottom + (h - stampBottom - pad - ft.Height) * 0.42));
            return;
        }

        DrawCompactEventPills(ctx, new Rect(pad, stampBottom + 10, w - pad * 2, h - stampBottom - pad - 10), todayEvents, full, ink, sec);
    }

    private void RenderMedium4x2(
        DrawingContext ctx, double w, double h, DateTime now,
        bool full, Color ink, Color sec, Color sep, Color red)
    {
        var padX = Math.Clamp(w * 0.048, 16, 22);
        var padY = Math.Clamp(h * 0.09, 14, 20);
        var gutter = 16.0;
        var colW = (w - padX * 2 - gutter) * 0.5;
        var rightX = padX + colW + gutter;

        // Left column: date stamp + today's events
        var stampBottom = DrawDateStamp(ctx, padX, padY, now, ink, sec, sep, red);
        var todayEvents = GetEventsForDay(now.Date);
        if (todayEvents.Count == 0)
        {
            var ft = MakeText("今天无其他日程", 12.5, FontWeight.Regular, new SolidColorBrush(sec));
            ctx.DrawText(ft, new Point(padX, stampBottom + (h - stampBottom - padY - ft.Height) * 0.44));
        }
        else
        {
            DrawCompactEventPills(ctx, new Rect(padX, stampBottom + 10, colW, h - stampBottom - padY - 10), todayEvents, full, ink, sec);
        }

        // Right column: upcoming day header + holiday/event pill
        var (upDate, upEvents) = FindUpcomingDay(now.Date);
        var hdrFt = MakeText($"{upDate.Month}月{upDate.Day}日 {ChineseLunarHelper.FormatFullWeekday(upDate)}", 12.0, FontWeight.SemiBold, new SolidColorBrush(sec));
        ctx.DrawText(hdrFt, new Point(rightX, padY + 4));

        var pillsRect = new Rect(rightX, padY + 4 + hdrFt.Height + 8, colW, h - padY * 2 - hdrFt.Height - 12);
        if (upEvents.Count == 0)
        {
            var ft = MakeText("近期无日程", 12.0, FontWeight.Regular, new SolidColorBrush(sec));
            ctx.DrawText(ft, new Point(rightX, pillsRect.Y + 4));
        }
        else
        {
            DrawCompactEventPills(ctx, pillsRect, upEvents, full, ink, sec);
        }
    }

    private void RenderTimeline(
        DrawingContext ctx, double w, double h, DateTime now,
        int todayHourCount, int tomorrowEndHour,
        bool full, Color ink, Color sec, Color sep, Color grid, Color red)
    {
        var padX = Math.Clamp(w * 0.048, 16, 22);
        var padY = Math.Clamp(h * 0.038, 14, 22);
        var gutter = 16.0;
        var colW = (w - padX * 2 - gutter) * 0.5;
        var rightX = padX + colW + gutter;

        var stampBottom = DrawDateStamp(ctx, padX, padY, now, ink, sec, sep, red);
        var tmrHdr = MakeText("明天", 12.0, FontWeight.SemiBold, new SolidColorBrush(sec));
        ctx.DrawText(tmrHdr, new Point(rightX + 36, padY + 4));

        var gridTopLeft = stampBottom + 16;
        var gridTopRight = stampBottom + 6;
        var gridBottom = h - padY - 6;

        // Left column: Today hourly timeline with live red current-time indicator
        var todayStart = now.Date.AddHours(now.Hour);
        var todayTimed = GetTimedEvents(todayStart, todayStart.AddHours(todayHourCount - 1));
        DrawHourlyColumn(ctx, new Rect(padX, gridTopLeft, colW, Math.Max(40, gridBottom - gridTopLeft)), now.Hour, todayHourCount, todayStart, todayTimed, true, now, full, ink, sec, grid, red);

        // Right column: Tomorrow hourly timeline (9时..16时 or 9时..21时)
        const int tmrStartHour = 9;
        var tmrCount = tomorrowEndHour - tmrStartHour + 1;
        var tmrStart = now.Date.AddDays(1).AddHours(tmrStartHour);
        var tmrTimed = GetTimedEvents(tmrStart, tmrStart.AddHours(tmrCount - 1));
        DrawHourlyColumn(ctx, new Rect(rightX, gridTopRight, colW, Math.Max(40, gridBottom - gridTopRight)), tmrStartHour, tmrCount, tmrStart, tmrTimed, false, now, full, ink, sec, grid, red);
    }

    private static void DrawHourlyColumn(
        DrawingContext ctx, Rect area, int startHour, int hourCount, DateTime windowStart,
        IReadOnlyList<CalendarEvent> timedEvents, bool drawNowLine, DateTime now,
        bool full, Color ink, Color sec, Color grid, Color red)
    {
        if (hourCount < 2) return;
        var intervals = hourCount - 1;
        var hourH = area.Height / intervals;
        const double labelW = 30.0;
        const double gap = 6.0;
        var lineX1 = area.X + labelW + gap;
        var lineX2 = area.Right;
        var gridPen = new Pen(new SolidColorBrush(grid), 0.9);
        var secBrush = new SolidColorBrush(sec);

        for (var i = 0; i < hourCount; i++)
        {
            var displayH = (startHour + i) % 24;
            var y = area.Y + i * hourH;
            var lbl = MakeText($"{displayH}时", 11.0, FontWeight.Medium, secBrush);
            ctx.DrawText(lbl, new Point(area.X + labelW - lbl.Width, y - lbl.Height * 0.5));
            ctx.DrawLine(gridPen, new Point(lineX1, y), new Point(lineX2, y));
        }

        var windowEnd = windowStart.AddHours(intervals);
        foreach (var ev in timedEvents)
        {
            var s = ev.Start < windowStart ? windowStart : ev.Start;
            var e = ev.End > windowEnd ? windowEnd : ev.End;
            if (e <= s) continue;

            var top = area.Y + (s - windowStart).TotalHours * hourH;
            var bot = area.Y + (e - windowStart).TotalHours * hourH;
            var blockRect = new Rect(lineX1 + 2, top + 1, Math.Max(16, lineX2 - lineX1 - 3), Math.Max(18, bot - top - 2));

            var accent = full && Color.TryParse(ev.AccentHex, out var parsed) ? parsed : (full ? Color.Parse("#007AFF") : ink);
            ctx.DrawRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(accent, full ? 0.13 : 0.15)), null, new RoundedRect(blockRect, 5));
            ctx.DrawRectangle(new SolidColorBrush(accent), null, new RoundedRect(new Rect(blockRect.X, blockRect.Y + 2, 3, Math.Max(4, blockRect.Height - 4)), 1.5));

            var titleFt = MakeText(ev.Title, 11.0, FontWeight.SemiBold, new SolidColorBrush(ink), Math.Max(10, blockRect.Width - 10));
            ctx.DrawText(titleFt, new Point(blockRect.X + 7, blockRect.Y + 2));
        }

        if (drawNowLine)
        {
            var nowY = area.Y + Math.Clamp(now.Minute / 60.0, 0, intervals) * hourH;
            var redBrush = new SolidColorBrush(red);
            ctx.DrawEllipse(redBrush, null, new Point(area.X + 3.5, nowY), 3.5, 3.5);
            ctx.DrawLine(new Pen(redBrush, 1.7), new Point(area.X + 3.5, nowY), new Point(lineX2, nowY));
        }
    }

    private static double DrawDateStamp(DrawingContext ctx, double x, double y, DateTime now, Color ink, Color sec, Color sep, Color red)
    {
        var dayFt = MakeText(now.Day.ToString(CultureInfo.InvariantCulture), 29.0, FontWeight.Regular, new SolidColorBrush(ink));
        ctx.DrawText(dayFt, new Point(x, y - 3));

        var curX = x + dayFt.Width + 7;
        var stampH = Math.Max(26, dayFt.Height - 8);
        var sepTop = y + 2;
        var sepBot = sepTop + stampH - 2;
        ctx.DrawLine(new Pen(new SolidColorBrush(sep), 1.0), new Point(curX, sepTop), new Point(curX, sepBot));
        curX += 8;

        var lunarDay = ChineseLunarHelper.FormatLunarDayOnly(now);
        var lunarW = DrawStackedPair(ctx, curX, sepTop, sepBot - sepTop, lunarDay, 10.5, FontWeight.Regular, new SolidColorBrush(sec));
        curX += lunarW + 8;

        var wk = ChineseLunarHelper.FormatShortWeekday(now);
        DrawStackedPair(ctx, curX, sepTop, sepBot - sepTop, wk, 10.5, FontWeight.SemiBold, new SolidColorBrush(red));

        return Math.Max(sepBot, y + stampH);
    }

    private static double DrawStackedPair(DrawingContext ctx, double x, double top, double height, string text, double fontSize, FontWeight weight, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var chars = text.ToCharArray();
        var maxW = 0.0;
        var step = height / Math.Max(1, chars.Length);
        for (var i = 0; i < chars.Length; i++)
        {
            var ft = MakeText(chars[i].ToString(), fontSize, weight, brush);
            if (ft.Width > maxW) maxW = ft.Width;
            ctx.DrawText(ft, new Point(x, top + i * step + (step - ft.Height) * 0.5));
        }
        return maxW;
    }

    private static void DrawCompactEventPills(DrawingContext ctx, Rect area, IReadOnlyList<CalendarEvent> list, bool full, Color ink, Color sec)
    {
        var y = area.Y;
        const double pillH = 26.0;
        const double gap = 6.0;

        foreach (var ev in list)
        {
            if (y + pillH > area.Bottom) break;
            var r = new Rect(area.X, y, area.Width, pillH);
            CalendarListView.DrawEventPillShared(ctx, r, 7.0, ev, full, ink, sec, showTime: false);
            y += pillH + gap;
        }
    }

    private IReadOnlyList<CalendarEvent> GetEventsForDay(DateTime date)
        => events.Where(e => e.Start.Date <= date && (e.IsAllDay ? e.End.Date > date : e.End.Date >= date)).ToList();

    private IReadOnlyList<CalendarEvent> GetTimedEvents(DateTime start, DateTime end)
        => events.Where(e => !e.IsAllDay && e.End > start && e.Start < end).ToList();

    private (DateTime Date, IReadOnlyList<CalendarEvent> Events) FindUpcomingDay(DateTime today)
    {
        var next = events
            .Where(e => e.Start.Date > today)
            .OrderBy(e => e.Start.Date)
            .FirstOrDefault();
        if (next != null)
        {
            var d = next.Start.Date;
            return (d, GetEventsForDay(d));
        }
        return (today.AddDays(1), []);
    }

    private static FormattedText MakeText(string text, double size, FontWeight weight, IBrush brush, double maxWidth = double.PositiveInfinity)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight), size, brush);
        if (!double.IsInfinity(maxWidth))
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxTextHeight = size * 1.5;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        if (attached) CalendarEventRegistry.AnyProviderChanged -= OnProviderChanged;
        loadCts?.Cancel();
        loadCts?.Dispose();
    }
}
