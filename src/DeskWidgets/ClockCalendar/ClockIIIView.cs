using System.Globalization;
using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// Clock III ("时钟 III", 2×2): rounded-square dial with 60 radial perimeter
/// ticks, cardinal 12/3/6/9 numerals, and classic Apple analog hands.
/// </summary>
public sealed class ClockIIIView : FixedWidgetBase<ClockModel>
{
    public override string? LinkedNativeAppId => "clock";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    private static readonly Typeface NumeralTypeface = new(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private TimeZoneInfo? cachedTimeZone;
    private readonly Avalonia.Threading.DispatcherTimer tickTimer;

    public ClockIIIView() : this(new ClockModel(), null) { }

    public ClockIIIView(ClockModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        cachedTimeZone = ClockDrawHelper.TryResolveTimeZone(Model.TimeZoneId);
        tickTimer = RegisterTimer(
            Model.ShowSecondHand ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(1000),
            InvalidateVisual);
    }

    protected override void OnModelUpdated(ClockModel previous, ClockModel current, WidgetLayout layout)
    {
        cachedTimeZone = ClockDrawHelper.TryResolveTimeZone(current.TimeZoneId);
        tickTimer.Interval = current.ShowSecondHand
            ? TimeSpan.FromMilliseconds(50)
            : TimeSpan.FromMilliseconds(1000);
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

        var fullCardBg = WidgetHelper.FullColorCardBackground(isDark);
        if (mode == VisualMode.FullColor)
            context.FillRectangle(PaintCache.Brush(fullCardBg), rect);

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var inkColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var minorTickColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#545458") : Color.Parse("#BDBDC2"))
            : WidgetHelper.WithAlpha(monoFg, 0.36);
        var secondColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorAccentOrange(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.85);

        var inkBrush = PaintCache.Brush(inkColor);
        var dim = Math.Min(w, h);
        var cx = w * 0.5;
        var cy = h * 0.5;
        var center = new Point(cx, cy);

        var edgeMargin = Math.Clamp(dim * 0.048, 6.0, 12.0);
        var halfW = Math.Max(4.0, w * 0.5 - edgeMargin);
        var halfH = Math.Max(4.0, h * 0.5 - edgeMargin);
        var insetCornerR = Math.Clamp(radius - edgeMargin, 4.0, Math.Min(halfW, halfH));
        var majorPen = PaintCache.Pen(inkColor, Math.Max(1.3, dim * 0.0085), PenLineCap.Round);
        var minorPen = PaintCache.Pen(minorTickColor, Math.Max(1.1, dim * 0.007), PenLineCap.Round);

        for (var i = 0; i < 60; i++)
        {
            var angle = (i * 6.0 - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var isMajor = i % 5 == 0;
            var isCardinal = i % 15 == 0;

            var rOuter = ClockDrawHelper.RoundedRectRadius(angle, halfW, halfH, insetCornerR);
            var len = isMajor ? (isCardinal ? dim * 0.080 : dim * 0.148) : dim * 0.056;
            var rInner = rOuter - len;

            context.DrawLine(
                isMajor ? majorPen : minorPen,
                new Point(cx + cos * rInner, cy + sin * rInner),
                new Point(cx + cos * rOuter, cy + sin * rOuter));
        }

        var numFontSize = Math.Clamp(dim * 0.125, 14, 28);
        var numOffset = dim * 0.275;
        ReadOnlySpan<(string Label, double Dx, double Dy)> cardinals =
        [
            ("12", 0, -numOffset),
            ("3", numOffset, 0),
            ("6", 0, numOffset),
            ("9", -numOffset, 0),
        ];

        foreach (var (lbl, dx, dy) in cardinals)
        {
            var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, NumeralTypeface, numFontSize, inkBrush);
            context.DrawText(ft, new Point(cx + dx - ft.Width * 0.5, cy + dy - ft.Height * 0.5));
        }

        var now = ClockDrawHelper.NowIn(cachedTimeZone);
        var sec = now.Second + now.Millisecond / 1000.0;
        var min = now.Minute + sec / 60.0;
        var hr = (now.Hour % 12) + min / 60.0;

        var hrAngle = (hr * 30.0 - 90.0) * Math.PI / 180.0;
        var minAngle = (min * 6.0 - 90.0) * Math.PI / 180.0;
        var secAngle = (sec * 6.0 - 90.0) * Math.PI / 180.0;

        var dialR = dim * 0.44;
        ClockDrawHelper.DrawAppleHand(context, center, hrAngle, dialR * 0.14, dialR * 0.56, dialR * 0.026, dialR * 0.068, inkColor, mode, shadowAlpha: 0x22, shadowOffsetY: 1.2);
        ClockDrawHelper.DrawAppleHand(context, center, minAngle, dialR * 0.14, dialR * 0.96, dialR * 0.024, dialR * 0.062, inkColor, mode, shadowAlpha: 0x22, shadowOffsetY: 1.2);
        context.DrawEllipse(inkBrush, null, center, dialR * 0.056, dialR * 0.056);

        if (Model.ShowSecondHand)
        {
            var secBrush = PaintCache.Brush(secondColor);
            var secPen = PaintCache.Pen(secondColor, Math.Max(1.2, dialR * 0.017), PenLineCap.Round);
            var cos = Math.Cos(secAngle);
            var sin = Math.Sin(secAngle);
            context.DrawLine(
                secPen,
                new Point(cx - cos * dialR * 0.16, cy - sin * dialR * 0.16),
                new Point(cx + cos * dialR * 0.98, cy + sin * dialR * 0.98));
            context.DrawEllipse(secBrush, null, center, dialR * 0.036, dialR * 0.036);
            context.DrawEllipse(mode == VisualMode.FullColor ? PaintCache.Brush(fullCardBg) : Brushes.Transparent, null, center, dialR * 0.016, dialR * 0.016);
        }
    }
}
