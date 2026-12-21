using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// Clock II ("时钟 II", 2×2): rounded-square card with 60 perimeter
/// seconds ticks and bold condensed center time.
/// </summary>
public sealed class ClockIIView : FixedWidgetBase<ClockModel>
{
    public override string? LinkedNativeAppId => "clock";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    private static readonly Typeface TimeTypeface = new(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.ExtraBold);
    private static readonly Typeface AmPmTypeface = new(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface DateTypeface = new(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);

    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private TimeZoneInfo? cachedTimeZone;
    private readonly DispatcherTimer clockTimer;

    public ClockIIView() : this(new ClockModel(), null) { }

    public ClockIIView(ClockModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        cachedTimeZone = ClockDrawHelper.TryResolveTimeZone(Model.TimeZoneId);
        clockTimer = RegisterTimer(TimeSpan.FromMilliseconds(Model.ShowSecondHand ? 200 : 1000), InvalidateVisual);
    }

    protected override void OnModelUpdated(ClockModel previous, ClockModel current, WidgetLayout layout)
    {
        cachedTimeZone = ClockDrawHelper.TryResolveTimeZone(current.TimeZoneId);
        var interval = TimeSpan.FromMilliseconds(current.ShowSecondHand ? 200 : 1000);
        if (clockTimer.Interval != interval)
        {
            var wasEnabled = clockTimer.IsEnabled;
            clockTimer.Interval = interval;
            if (wasEnabled && !clockTimer.IsEnabled)
                clockTimer.Start();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = ResolveVisualMode();
        var isDark = IsDarkMode;
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        if (mode == VisualMode.FullColor)
            context.FillRectangle(PaintCache.Brush(WidgetHelper.FullColorCardBackground(isDark)), rect);

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var activeColor = mode == VisualMode.FullColor
            ? (isDark ? Colors.White : Colors.Black)
            : monoFg;
        var inactiveColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#48484A") : Color.Parse("#C7C7CC"))
            : WidgetHelper.WithAlpha(monoFg, 0.30);

        var now = ClockDrawHelper.NowIn(cachedTimeZone);
        var currentSecond = now.Second;
        var showSecondHand = Model.ShowSecondHand;
        var use24Hours = Model.Use24Hours;
        var showDate = Model.ShowDate;
        var dim = Math.Min(w, h);
        var cx = w * 0.5;
        var cy = h * 0.5;

        var edgeMargin = Math.Clamp(dim * 0.048, 6.0, 12.0);
        var halfW = Math.Max(4.0, w * 0.5 - edgeMargin);
        var halfH = Math.Max(4.0, h * 0.5 - edgeMargin);
        var insetCornerR = Math.Clamp(radius - edgeMargin, 4.0, Math.Min(halfW, halfH));
        var tickLen = dim * 0.046;
        var tickStroke = Math.Max(1.5, dim * 0.0115);
        var activePen = PaintCache.Pen(activeColor, tickStroke, PenLineCap.Round);
        var inactivePen = PaintCache.Pen(inactiveColor, tickStroke, PenLineCap.Round);

        for (var i = 0; i < 60; i++)
        {
            var angle = (i * 6.0 - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);

            var rOuter = ClockDrawHelper.RoundedRectRadius(angle, halfW, halfH, insetCornerR);
            var rInner = rOuter - tickLen;
            context.DrawLine(
                showSecondHand && i <= currentSecond ? activePen : inactivePen,
                new Point(cx + cos * rInner, cy + sin * rInner),
                new Point(cx + cos * rOuter, cy + sin * rOuter));
        }

        var timeText = use24Hours
            ? now.ToString("HH:mm", CultureInfo.InvariantCulture)
            : now.ToString("h:mm", CultureInfo.InvariantCulture);
        var fontSize = Math.Clamp(dim * (showDate ? 0.30 : 0.335), 30, 72);
        var ft = new FormattedText(
            timeText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            TimeTypeface,
            fontSize,
            PaintCache.Brush(activeColor));

        FormattedText? ampmFt = null;
        if (!use24Hours)
        {
            var ampmText = now.Hour < 12 ? "AM" : "PM";
            ampmFt = new FormattedText(
                ampmText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                AmPmTypeface,
                Math.Clamp(dim * 0.075, 9.0, 16.0),
                PaintCache.Brush(WidgetHelper.WithAlpha(activeColor, 0.62)));
        }

        FormattedText? dateFt = null;
        if (showDate)
        {
            var dateText = $"{now.Month}月{now.Day}日 {ChineseShortWeekday(now.DayOfWeek)}";
            dateFt = new FormattedText(
                dateText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                DateTypeface,
                Math.Clamp(dim * 0.086, 10.5, 19.0),
                PaintCache.Brush(WidgetHelper.WithAlpha(activeColor, 0.72)));
        }

        // Center the whole stack (optional AM/PM + time + optional date) vertically around the card center.
        var smallGap = Math.Max(1.0, dim * 0.012);
        var dateGap = Math.Max(3.0, dim * 0.032);
        var topExtra = ampmFt != null ? ampmFt.Height + smallGap : 0.0;
        var bottomExtra = dateFt != null ? dateGap + dateFt.Height : 0.0;
        var cursorY = cy - (topExtra + ft.Height + bottomExtra) * 0.5;

        if (ampmFt != null)
        {
            context.DrawText(ampmFt, new Point(cx - ampmFt.Width * 0.5, cursorY));
            cursorY += ampmFt.Height + smallGap;
        }

        using (context.PushTransform(
            Matrix.CreateTranslation(-cx, -cy)
            * Matrix.CreateScale(0.76, 1.0)
            * Matrix.CreateTranslation(cx, cy)))
        {
            context.DrawText(ft, new Point(cx - ft.Width * 0.5, cursorY));
        }
        cursorY += ft.Height;

        if (dateFt != null)
        {
            context.DrawText(dateFt, new Point(cx - dateFt.Width * 0.5, cursorY + dateGap));
        }
    }

    private static string ChineseShortWeekday(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };
}
