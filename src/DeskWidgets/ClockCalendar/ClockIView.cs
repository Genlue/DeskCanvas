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
/// macOS 27 Clock I ("时钟 I", 2×2): circular dial floating inside the Liquid Glass frame.
/// </summary>
public sealed class ClockIView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans = [(2, 2)];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => true;

    private readonly ClockModel model;
    private readonly DispatcherTimer timer;
    private bool disposed;

    public ClockIView() : this(new ClockModel()) { }

    public ClockIView(ClockModel model)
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
                new SolidColorBrush(Color.FromArgb(isDark ? (byte)0x45 : (byte)0x20, 0, 0, 0)),
                null,
                new Point(center.X, center.Y + 1.5),
                radius + 0.8,
                radius + 0.8);
            context.DrawEllipse(new SolidColorBrush(fullDialColor), null, center, radius, radius);
        }
        else
        {
            var faceFill = new SolidColorBrush(WidgetHelper.WithAlpha(monoFg, 0.08));
            var facePen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(monoFg, 0.22)), 1.0);
            context.DrawEllipse(faceFill, facePen, center, radius, radius);
        }

        var inkColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorPrimaryInk(isDark)
            : monoFg;
        var minorTickColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#545458") : Color.Parse("#B5B5BA"))
            : WidgetHelper.WithAlpha(monoFg, 0.42);
        var secondHandColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorAccentOrange(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.85);

        var inkBrush = new SolidColorBrush(inkColor);
        var majorTickPen = new Pen(inkBrush, Math.Max(1.6, radius * 0.024), lineCap: PenLineCap.Round);
        var minorTickPen = new Pen(new SolidColorBrush(minorTickColor), Math.Max(1.2, radius * 0.019), lineCap: PenLineCap.Round);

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
        var typeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

        for (var hNum = 1; hNum <= 12; hNum++)
        {
            var angle = (hNum * 30.0 - 90.0) * Math.PI / 180.0;
            var ft = new FormattedText(
                hNum.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                inkBrush);
            var x = center.X + Math.Cos(angle) * numRadius - ft.Width * 0.5;
            var y = center.Y + Math.Sin(angle) * numRadius - ft.Height * 0.5;
            context.DrawText(ft, new Point(x, y));
        }

        var now = ResolveNow();
        var sec = now.Second + now.Millisecond / 1000.0;
        var min = now.Minute + sec / 60.0;
        var hr = (now.Hour % 12) + min / 60.0;

        var hourAngle = (hr * 30.0 - 90.0) * Math.PI / 180.0;
        var minAngle = (min * 6.0 - 90.0) * Math.PI / 180.0;
        var secAngle = (sec * 6.0 - 90.0) * Math.PI / 180.0;

        DrawAppleHand(context, center, hourAngle, radius * 0.14, radius * 0.52, radius * 0.028, radius * 0.068, inkBrush, mode);
        DrawAppleHand(context, center, minAngle, radius * 0.14, radius * 0.84, radius * 0.026, radius * 0.062, inkBrush, mode);

        context.DrawEllipse(inkBrush, null, center, radius * 0.056, radius * 0.056);

        if (model.ShowSecondHand)
        {
            var secBrush = new SolidColorBrush(secondHandColor);
            var secPen = new Pen(secBrush, Math.Max(1.3, radius * 0.018), lineCap: PenLineCap.Round);
            var cos = Math.Cos(secAngle);
            var sin = Math.Sin(secAngle);
            var tail = new Point(center.X - cos * radius * 0.16, center.Y - sin * radius * 0.16);
            var tip = new Point(center.X + cos * radius * 0.90, center.Y + sin * radius * 0.90);
            context.DrawLine(secPen, tail, tip);

            context.DrawEllipse(secBrush, null, center, radius * 0.036, radius * 0.036);
            IBrush pinholeBrush = mode == VisualMode.FullColor ? new SolidColorBrush(fullDialColor) : Brushes.Transparent;
            context.DrawEllipse(pinholeBrush, null, center, radius * 0.016, radius * 0.016);
        }
    }

    private static void DrawAppleHand(
        DrawingContext ctx, Point center, double angle,
        double stemEnd, double tipLen, double stemWidth, double paddleWidth,
        IBrush brush, VisualMode mode)
    {
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);

        if (mode == VisualMode.FullColor)
        {
            var shadowOffset = new Point(center.X, center.Y + 1.4);
            var shadowBrush = new SolidColorBrush(Color.FromArgb(0x28, 0, 0, 0));
            var sPaddlePen = new Pen(shadowBrush, paddleWidth, lineCap: PenLineCap.Round);
            ctx.DrawLine(
                sPaddlePen,
                new Point(shadowOffset.X + cos * stemEnd, shadowOffset.Y + sin * stemEnd),
                new Point(shadowOffset.X + cos * tipLen, shadowOffset.Y + sin * tipLen));
        }

        var stemPen = new Pen(brush, stemWidth, lineCap: PenLineCap.Round);
        var paddlePen = new Pen(brush, paddleWidth, lineCap: PenLineCap.Round);

        ctx.DrawLine(stemPen, center, new Point(center.X + cos * stemEnd, center.Y + sin * stemEnd));
        ctx.DrawLine(
            paddlePen,
            new Point(center.X + cos * stemEnd, center.Y + sin * stemEnd),
            new Point(center.X + cos * tipLen, center.Y + sin * tipLen));
    }

    private DateTime ResolveNow()
    {
        if (!string.IsNullOrWhiteSpace(model.TimeZoneId))
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(model.TimeZoneId);
                return TimeZoneInfo.ConvertTime(DateTime.Now, tz);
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
