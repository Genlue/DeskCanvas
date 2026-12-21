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
/// Clock I ("时钟 I", 2×2): circular dial floating inside the Liquid Glass frame.
/// </summary>
public sealed class ClockIView : FixedWidgetBase<ClockModel>
{
    public override string? LinkedNativeAppId => "clock";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    private static readonly Typeface NumeralTypeface = new(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    public override bool UsesGlassFrameInColorful => true;

    private TimeZoneInfo? cachedTimeZone;
    private readonly Avalonia.Threading.DispatcherTimer tickTimer;

    public ClockIView() : this(new ClockModel(), null) { }

    public ClockIView(ClockModel model, IWidgetSession? session = null)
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
        var dim = Math.Min(w, h);
        var center = new Point(w * 0.5, h * 0.5);
        var radius = dim * 0.438;

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var fullDialColor = isDark ? Color.Parse("#242426") : Colors.White;
        if (mode == VisualMode.FullColor)
        {
            context.DrawEllipse(
                PaintCache.Brush(Color.FromArgb(isDark ? (byte)0x45 : (byte)0x20, 0, 0, 0)),
                null,
                new Point(center.X, center.Y + 1.5),
                radius + 0.8,
                radius + 0.8);
            context.DrawEllipse(PaintCache.Brush(fullDialColor), null, center, radius, radius);
        }
        else
        {
            context.DrawEllipse(
                PaintCache.Brush(monoFg, 0.08),
                PaintCache.Pen(monoFg, 0.22, 1.0),
                center,
                radius,
                radius);
        }

        var inkColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var minorTickColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#545458") : Color.Parse("#B5B5BA"))
            : WidgetHelper.WithAlpha(monoFg, 0.42);
        var secondHandColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorAccentOrange(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.85);

        var inkBrush = PaintCache.Brush(inkColor);
        var majorTickPen = PaintCache.Pen(inkColor, Math.Max(1.6, radius * 0.024), PenLineCap.Round);
        var minorTickPen = PaintCache.Pen(minorTickColor, Math.Max(1.2, radius * 0.019), PenLineCap.Round);

        var outerR = radius * 0.935;
        var majorInnerR = radius * 0.852;
        var minorInnerR = radius * 0.870;

        for (var i = 0; i < 60; i++)
        {
            var angle = (i * 6.0 - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var isMajor = i % 5 == 0;
            var innerR = isMajor ? majorInnerR : minorInnerR;
            context.DrawLine(
                isMajor ? majorTickPen : minorTickPen,
                new Point(center.X + cos * innerR, center.Y + sin * innerR),
                new Point(center.X + cos * outerR, center.Y + sin * outerR));
        }

        var numRadius = radius * 0.71;
        var fontSize = Math.Max(10.0, radius * 0.215);
        for (var hNum = 1; hNum <= 12; hNum++)
        {
            var angle = (hNum * 30.0 - 90.0) * Math.PI / 180.0;
            var ft = new FormattedText(
                hNum.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                NumeralTypeface,
                fontSize,
                inkBrush);
            context.DrawText(ft, new Point(
                center.X + Math.Cos(angle) * numRadius - ft.Width * 0.5,
                center.Y + Math.Sin(angle) * numRadius - ft.Height * 0.5));
        }

        var now = ClockDrawHelper.NowIn(cachedTimeZone);
        var sec = now.Second + now.Millisecond / 1000.0;
        var min = now.Minute + sec / 60.0;
        var hr = (now.Hour % 12) + min / 60.0;

        var hourAngle = (hr * 30.0 - 90.0) * Math.PI / 180.0;
        var minAngle = (min * 6.0 - 90.0) * Math.PI / 180.0;
        var secAngle = (sec * 6.0 - 90.0) * Math.PI / 180.0;

        ClockDrawHelper.DrawAppleHand(context, center, hourAngle, radius * 0.14, radius * 0.52, radius * 0.028, radius * 0.068, inkColor, mode);
        ClockDrawHelper.DrawAppleHand(context, center, minAngle, radius * 0.14, radius * 0.84, radius * 0.026, radius * 0.062, inkColor, mode);
        context.DrawEllipse(inkBrush, null, center, radius * 0.056, radius * 0.056);

        if (Model.ShowSecondHand)
        {
            var secBrush = PaintCache.Brush(secondHandColor);
            var secPen = PaintCache.Pen(secondHandColor, Math.Max(1.3, radius * 0.018), PenLineCap.Round);
            var cos = Math.Cos(secAngle);
            var sin = Math.Sin(secAngle);
            context.DrawLine(
                secPen,
                new Point(center.X - cos * radius * 0.16, center.Y - sin * radius * 0.16),
                new Point(center.X + cos * radius * 0.90, center.Y + sin * radius * 0.90));
            context.DrawEllipse(secBrush, null, center, radius * 0.036, radius * 0.036);
            context.DrawEllipse(mode == VisualMode.FullColor ? PaintCache.Brush(fullDialColor) : Brushes.Transparent, null, center, radius * 0.016, radius * 0.016);
        }
    }
}
