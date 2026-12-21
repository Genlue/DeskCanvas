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
/// macOS 27 Clock II ("时钟 II", 2×2): rounded-square card with 60 perimeter
/// seconds ticks and bold condensed center time.
/// </summary>
public sealed class ClockIIView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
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

    public ClockIIView() : this(new ClockModel()) { }

    public ClockIIView(ClockModel model)
    {
        this.model = model ?? new ClockModel();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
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

        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var activeColor = mode == VisualMode.FullColor
            ? (isDark ? Colors.White : Color.Parse("#000000"))
            : monoFg;
        var inactiveColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#48484A") : Color.Parse("#C7C7CC"))
            : WidgetHelper.WithAlpha(monoFg, 0.30);

        var now = ResolveNow();
        var currentSecond = now.Second;
        var dim = Math.Min(w, h);
        var cx = w * 0.5;
        var cy = h * 0.5;

        var edgeMargin = Math.Clamp(dim * 0.048, 6.0, 12.0);
        var halfW = Math.Max(4.0, w * 0.5 - edgeMargin);
        var halfH = Math.Max(4.0, h * 0.5 - edgeMargin);
        var insetCornerR = Math.Clamp(radius - edgeMargin, 4.0, Math.Min(halfW, halfH));
        var tickLen = dim * 0.046;
        var tickStroke = Math.Max(1.5, dim * 0.0115);
        var activePen = new Pen(new SolidColorBrush(activeColor), tickStroke, lineCap: PenLineCap.Round);
        var inactivePen = new Pen(new SolidColorBrush(inactiveColor), tickStroke, lineCap: PenLineCap.Round);

        for (var i = 0; i < 60; i++)
        {
            var angle = (i * 6.0 - 90.0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);

            var rOuter = RoundedRectRadius(angle, halfW, halfH, insetCornerR);
            var rInner = rOuter - tickLen;

            var p1 = new Point(cx + cos * rInner, cy + sin * rInner);
            var p2 = new Point(cx + cos * rOuter, cy + sin * rOuter);
            var isElapsed = i <= currentSecond;
            context.DrawLine(isElapsed ? activePen : inactivePen, p1, p2);
        }

        var timeText = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        var fontSize = Math.Clamp(dim * 0.335, 34, 72);
        var ft = new FormattedText(
            timeText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.ExtraBold),
            fontSize,
            new SolidColorBrush(activeColor));

        var scaleX = 0.76;
        using (context.PushTransform(
            Matrix.CreateTranslation(-cx, -cy)
            * Matrix.CreateScale(scaleX, 1.0)
            * Matrix.CreateTranslation(cx, cy)))
        {
            context.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
        }
    }

    internal static double RoundedRectRadius(double angleRad, double halfW, double halfH, double cornerR)
    {
        var ax = Math.Abs(Math.Cos(angleRad));
        var ay = Math.Abs(Math.Sin(angleRad));
        var tx = ax > 1e-9 ? halfW / ax : double.PositiveInfinity;
        var ty = ay > 1e-9 ? halfH / ay : double.PositiveInfinity;
        var tBox = Math.Min(tx, ty);

        var rc = Math.Clamp(cornerR, 0.0, Math.Min(halfW, halfH));
        var cx0 = halfW - rc;
        var cy0 = halfH - rc;
        var px = tBox * ax;
        var py = tBox * ay;
        if (px <= cx0 || py <= cy0)
            return tBox;

        var b = ax * cx0 + ay * cy0;
        var c = cx0 * cx0 + cy0 * cy0 - rc * rc;
        var disc = Math.Max(0.0, b * b - c);
        return b + Math.Sqrt(disc);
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
