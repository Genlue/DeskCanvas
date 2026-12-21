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
/// macOS 27 Golden Gate Calendar List widget ("日历 · 列表", 4×4 &amp; 4×8).
/// Groups today and upcoming 14 days with lunar dates and lavender holiday/solar-term pills.
/// </summary>
public sealed class CalendarListView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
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
    private DateTime lastDate = DateTime.MinValue;
    private CancellationTokenSource? loadCts;
    private bool attached;
    private bool disposed;

    public CalendarListView() : this(new CalendarModel()) { }

    public CalendarListView(CalendarModel model)
    {
        this.model = model ?? new CalendarModel();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) =>
        {
            if (DateTime.Today != lastDate.Date)
                _ = ReloadEventsAsync();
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
                    lastDate = today;
                    InvalidateVisual();
                });
            }
        }
        catch
        {
            // Keep existing list.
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
        var red = full ? WidgetHelper.FullColorAccentRed(isDark) : monoFg;

        var padX = Math.Clamp(w * 0.055, 16, 22);
        var padY = Math.Clamp(h * 0.042, 16, 22);
        var contentW = Math.Max(40, w - padX * 2);
        var maxY = h - padY;

        var today = DateTime.Today;
        var groups = BuildGroups(today);
        var y = padY;

        for (var gi = 0; gi < groups.Count; gi++)
        {
            var (date, isToday, dayEvents) = groups[gi];
            if (gi > 0) y += 18;
            if (y + 20 > maxY) break;

            // Section header: "12月20日 星期日 | 冬月十二"
            var dateStr = $"{date.Month}月{date.Day}日 {ChineseLunarHelper.FormatFullWeekday(date)}";
            var dateFt = MakeText(dateStr, 12.5, FontWeight.Bold, new SolidColorBrush(isToday ? red : sec));
            context.DrawText(dateFt, new Point(padX, y));

            if (model.ShowLunar)
            {
                var sepX = padX + dateFt.Width + 7;
                context.DrawLine(new Pen(new SolidColorBrush(sep), 1.0), new Point(sepX, y + 2), new Point(sepX, y + dateFt.Height - 2));
                var lunarFt = MakeText(ChineseLunarHelper.FormatLunarMonthDay(date), 12.5, FontWeight.Medium, new SolidColorBrush(sec));
                context.DrawText(lunarFt, new Point(sepX + 7, y));
            }

            y += dateFt.Height + 9;

            if (dayEvents.Count == 0 && isToday)
            {
                var emptyFt = MakeText("今天无其他日程", 13.0, FontWeight.Regular, new SolidColorBrush(sec));
                if (y + emptyFt.Height <= maxY)
                {
                    context.DrawText(emptyFt, new Point(padX, y));
                    y += emptyFt.Height;
                }
                continue;
            }

            const double pillH = 29.0;
            const double pillGap = 6.0;
            for (var ei = 0; ei < dayEvents.Count; ei++)
            {
                if (y + pillH > maxY) return;
                DrawEventPillShared(context, new Rect(padX, y, contentW, pillH), 7.0, dayEvents[ei], full, ink, sec, showTime: true);
                y += pillH + (ei < dayEvents.Count - 1 ? pillGap : 0);
            }
        }
    }

    private List<(DateTime Date, bool IsToday, List<CalendarEvent> Events)> BuildGroups(DateTime today)
    {
        var map = new SortedDictionary<DateTime, List<CalendarEvent>>
        {
            [today] = [],
        };

        foreach (var ev in events)
        {
            var d = ev.Start.Date < today ? today : ev.Start.Date;
            if (d > today.AddDays(14)) continue;
            if (!map.TryGetValue(d, out var list))
            {
                list = [];
                map[d] = list;
            }
            list.Add(ev);
        }

        return map.Select(kv => (kv.Key, kv.Key == today, kv.Value)).ToList();
    }

    internal static void DrawEventPillShared(
        DrawingContext ctx, Rect rect, double radius, CalendarEvent ev,
        bool full, Color ink, Color sec, bool showTime)
    {
        var rounded = new RoundedRect(rect, radius);
        var isHoliday = ev.Kind == CalendarEventKind.HolidayOrSolarTerm;
        var darkFull = full && ink.R > 180;

        var timeLabel = ev.IsAllDay ? "全天" : ev.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        var timeColor = isHoliday && full
            ? (darkFull ? Color.Parse("#D2A8F2") : Color.Parse("#8A5CA8"))
            : sec;
        var timeFt = showTime ? MakeText(timeLabel, 12.0, FontWeight.Medium, new SolidColorBrush(timeColor)) : null;
        var rightBound = timeFt != null ? rect.Right - 10 - timeFt.Width - 6 : rect.Right - 8;

        if (isHoliday)
        {
            var pillBg = full
                ? (darkFull ? Color.FromArgb(46, 191, 90, 242) : Color.Parse("#F7EFFA"))
                : WidgetHelper.WithAlpha(ink, 0.12);
            var badgeBg = full
                ? (darkFull ? Color.Parse("#BF5AF2") : Color.Parse("#AF52DE"))
                : WidgetHelper.WithAlpha(ink, 0.85);
            var starColor = full ? Colors.White : (ink.R + ink.G + ink.B > 380 ? Color.Parse("#1C1C1E") : Colors.White);
            var titleColor = full
                ? (darkFull ? Color.Parse("#E8C6FF") : Color.Parse("#5E2A7E"))
                : ink;

            ctx.DrawRectangle(new SolidColorBrush(pillBg), null, rounded);

            var badgeR = Math.Clamp(rect.Height * 0.29, 6.5, 9.0);
            var badgeCenter = new Point(rect.X + 7 + badgeR, rect.Y + rect.Height * 0.5);
            ctx.DrawEllipse(new SolidColorBrush(badgeBg), null, badgeCenter, badgeR, badgeR);
            DrawFivePointStar(ctx, badgeCenter, badgeR * 0.66, badgeR * 0.28, new SolidColorBrush(starColor));

            var titleX = badgeCenter.X + badgeR + 7;
            var titleFt = MakeText(ev.Title, 13.0, FontWeight.SemiBold, new SolidColorBrush(titleColor), Math.Max(20, rightBound - titleX));
            ctx.DrawText(titleFt, new Point(titleX, rect.Y + (rect.Height - titleFt.Height) * 0.5));
        }
        else
        {
            var accent = full && Color.TryParse(ev.AccentHex, out var parsed) ? parsed : (full ? WidgetHelper.FullColorAccentBlue(darkFull) : ink);
            ctx.DrawRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(accent, darkFull ? 0.22 : (full ? 0.12 : 0.14))), null, rounded);
            ctx.DrawRectangle(new SolidColorBrush(accent), null, new RoundedRect(new Rect(rect.X + 4, rect.Y + 5, 3, Math.Max(6, rect.Height - 10)), 1.5));

            var titleX = rect.X + 14;
            var titleFt = MakeText(ev.Title, 13.0, FontWeight.SemiBold, new SolidColorBrush(ink), Math.Max(20, rightBound - titleX));
            ctx.DrawText(titleFt, new Point(titleX, rect.Y + (rect.Height - titleFt.Height) * 0.5));
        }

        if (timeFt != null)
        {
            ctx.DrawText(timeFt, new Point(rect.Right - 10 - timeFt.Width, rect.Y + (rect.Height - timeFt.Height) * 0.5));
        }
    }

    private static void DrawFivePointStar(DrawingContext ctx, Point c, double outerR, double innerR, IBrush fill)
    {
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            for (var i = 0; i < 10; i++)
            {
                var r = i % 2 == 0 ? outerR : innerR;
                var a = -Math.PI * 0.5 + i * Math.PI / 5.0;
                var pt = new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r);
                if (i == 0) gc.BeginFigure(pt, true);
                else gc.LineTo(pt);
            }
            gc.EndFigure(true);
        }
        ctx.DrawGeometry(fill, null, g);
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
