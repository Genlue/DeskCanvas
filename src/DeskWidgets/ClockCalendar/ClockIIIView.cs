using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// macOS 27 Clock III ("时钟 III", 2×2): rounded-square dial with 60 radial perimeter
/// ticks, cardinal 12/3/6/9 numerals, and classic Apple analog hands.
/// </summary>
public sealed class ClockIIIView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans = [(2, 2)];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private readonly ClockModel model;
    private readonly DispatcherTimer timer;
    private bool disposed;

    public ClockIIIView() : this(new ClockModel()) { }

    public ClockIIIView(ClockModel model)
    {
        this.model = model ?? new ClockModel();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => InvalidateVisual();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    public void Refresh(WidgetLayout layout) => InvalidateVisual();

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

        var fullCardBg = WidgetHelper.FullColorCardBackground(isDark);
        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(fullCardBg), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var inkColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorPrimaryInk(isDark)
            : monoFg;
        var minorTickColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#545458") : Color.Parse("#BDBDC2"))
            : WidgetHelper.WithAlpha(monoFg, 0.36);
        var secondColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorAccentOrange(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.85);

        var inkBrush = new SolidColorBrush(inkColor);
        var dim = Math.Min(w, h);
        var cx = w * 0.5;
        var cy = h * 0.5;
        var center = new Point(cx, cy);

        var edgeMargin = Math.Clamp(dim * 0.048, 6.0, 12.0);
        var halfW = Math.Max(4.0, w * 0.5 - edgeMargin);
        var halfH = Math.Max(4.0, h * 0.5 - edgeMargin);
        var insetCornerR = Math.Clamp(radius - edgeMargin, 4.0, Math.Min(halfW, halfH));
        var majorPen = new Pen(inkBrush, Math.Max(1.3, dim * 0.0085), lineCap: PenLineCap.Round);
        var minorPen = new Pen(new SolidColorBrush(minorTickColor), Math.Max(1.1, dim * 0.007), lineCap: PenLineCap.Round);

        for (var i = 0; i < 60; i++)
        {
            var angle = (i * 6.0 - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var isMajor = i % 5 == 0;
            var isCardinal = i % 15 == 0;

            var rOuter = ClockIIView.RoundedRectRadius(angle, halfW, halfH, insetCornerR);
            var len = isMajor
                ? (isCardinal ? dim * 0.080 : dim * 0.148)
                : dim * 0.056;
            var rInner = rOuter - len;

            context.DrawLine(
                isMajor ? majorPen : minorPen,
                new Point(cx + cos * rInner, cy + sin * rInner),
                new Point(cx + cos * rOuter, cy + sin * rOuter));
        }

        var numFontSize = Math.Clamp(dim * 0.125, 14, 28);
        var numTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var numOffset = dim * 0.275;
        var cardinals = new (string Label, double Dx, double Dy)[]
        {
            ("12", 0, -numOffset),
            ("3", numOffset, 0),
            ("6", 0, numOffset),
            ("9", -numOffset, 0),
        };

        foreach (var (lbl, dx, dy) in cardinals)
        {
            var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, numTypeface, numFontSize, inkBrush);
            context.DrawText(ft, new Point(cx + dx - ft.Width * 0.5, cy + dy - ft.Height * 0.5));
        }

        var now = ResolveNow();
        var sec = now.Second + now.Millisecond / 1000.0;
        var min = now.Minute + sec / 60.0;
        var hr = (now.Hour % 12) + min / 60.0;

        var hrAngle = (hr * 30.0 - 90.0) * Math.PI / 180.0;
        var minAngle = (min * 6.0 - 90.0) * Math.PI / 180.0;
        var secAngle = (sec * 6.0 - 90.0) * Math.PI / 180.0;

        var dialR = dim * 0.44;
        DrawHand(context, center, hrAngle, dialR * 0.14, dialR * 0.56, dialR * 0.026, dialR * 0.068, inkBrush, mode);
        DrawHand(context, center, minAngle, dialR * 0.14, dialR * 0.96, dialR * 0.024, dialR * 0.062, inkBrush, mode);
        context.DrawEllipse(inkBrush, null, center, dialR * 0.056, dialR * 0.056);

        if (model.ShowSecondHand)
        {
            var secBrush = new SolidColorBrush(secondColor);
            var secPen = new Pen(secBrush, Math.Max(1.2, dialR * 0.017), lineCap: PenLineCap.Round);
            var cos = Math.Cos(secAngle);
            var sin = Math.Sin(secAngle);
            context.DrawLine(
                secPen,
                new Point(cx - cos * dialR * 0.16, cy - sin * dialR * 0.16),
                new Point(cx + cos * dialR * 0.98, cy + sin * dialR * 0.98));
            context.DrawEllipse(secBrush, null, center, dialR * 0.036, dialR * 0.036);
            context.DrawEllipse(mode == VisualMode.FullColor ? new SolidColorBrush(fullCardBg) : Brushes.Transparent, null, center, dialR * 0.016, dialR * 0.016);
        }
    }

    private static void DrawHand(
        DrawingContext ctx, Point center, double angle,
        double stemEnd, double tipLen, double stemW, double paddleW,
        IBrush brush, VisualMode mode)
    {
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        if (mode == VisualMode.FullColor)
        {
            var shPen = new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)), paddleW, lineCap: PenLineCap.Round);
            ctx.DrawLine(
                shPen,
                new Point(center.X + cos * stemEnd, center.Y + 1.2 + sin * stemEnd),
                new Point(center.X + cos * tipLen, center.Y + 1.2 + sin * tipLen));
        }

        ctx.DrawLine(new Pen(brush, stemW, lineCap: PenLineCap.Round), center, new Point(center.X + cos * stemEnd, center.Y + sin * stemEnd));
        ctx.DrawLine(
            new Pen(brush, paddleW, lineCap: PenLineCap.Round),
            new Point(center.X + cos * stemEnd, center.Y + sin * stemEnd),
            new Point(center.X + cos * tipLen, center.Y + sin * tipLen));
    }

    private DateTime ResolveNow()
    {
        if (!string.IsNullOrWhiteSpace(model.TimeZoneId))
        {
            try
            {
                return TimeZoneInfo.ConvertTime(DateTime.Now, TimeZoneInfo.FindSystemTimeZoneById(model.TimeZoneId));
            }
            catch { }
        }
        return DateTime.Now;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
    }
}
