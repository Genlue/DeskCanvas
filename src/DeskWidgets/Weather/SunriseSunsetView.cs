using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Sunrise &amp; Sunset 2×2 widget (日出与日落):
/// Sky gradient, sunrise/sunset header icon + next event label, large tabular event time,
/// full-width sinusoidal solar arc with horizon line and live sun position dot,
/// and opposite event footer.
/// </summary>
public sealed class SunriseSunsetView : WeatherWidgetBase
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    public SunriseSunsetView() : this(new WeatherModel(), null) { }

    public SunriseSunsetView(WeatherModel model, IWidgetSession? session = null) : base(model, session)
    {
        RegisterTimer(TimeSpan.FromMinutes(1), InvalidateVisual);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var now = snapshot.UtcOffsetSeconds.HasValue
            ? DateTime.UtcNow.AddSeconds(snapshot.UtcOffsetSeconds.Value)
            : DateTime.Now;
        var hasSunTimes = !snapshot.IsUnavailable && snapshot.TodaySunrise.HasValue && snapshot.TodaySunset.HasValue;
        var sunrise = snapshot.TodaySunrise;
        var sunset = snapshot.TodaySunset;
        var nextSunrise = snapshot.TomorrowSunrise ?? sunrise?.AddDays(1);

        var isDaytime = hasSunTimes && now >= sunrise!.Value && now < sunset!.Value;
        var showSunsetNext = !hasSunTimes || now < sunset!.Value;

        var primaryLabel = showSunsetNext ? "日落" : "日出";
        DateTime? primaryTime = hasSunTimes
            ? (showSunsetNext ? sunset : (now < sunrise!.Value ? sunrise : nextSunrise))
            : null;
        var secondaryText = showSunsetNext
            ? $"日出: {FormatShortTime(sunrise)}"
            : $"日落: {FormatShortTime(sunset)}";

        var mode = WidgetHelper.ResolveVisualMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using (context.PushClip(new RoundedRect(rect, radius)))
        {
            if (mode == VisualMode.FullColor)
            {
                var bg = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    GradientStops = isDaytime
                        ?
                        [
                            new GradientStop(Color.Parse("#1F62AE"), 0.0),
                            new GradientStop(Color.Parse("#4B8FD3"), 1.0),
                        ]
                        :
                        [
                            new GradientStop(Color.Parse("#225C9C"), 0.0),
                            new GradientStop(Color.Parse("#4687C9"), 1.0),
                        ],
                };
                context.DrawRectangle(bg, null, rect);
            }

            var primaryColor = mode switch
            {
                VisualMode.FullColor => Colors.White,
                VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
                _ => WidgetHelper.ResolveMonoColor(this, Colors.White),
            };
            IBrush primaryBrush = new SolidColorBrush(primaryColor);
            IBrush secondaryBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.90));

            var s = Math.Min(w, h) / 170.0;
            var pad = Math.Clamp(15.0 * s, 10.0, 20.0);

            // Top row: Horizon sun icon + "日落" / "日出"
            var iconSize = 14.5 * s;
            var headerFt = WeatherDrawHelper.MakeText(primaryLabel, 13.0 * s, FontWeight.SemiBold, secondaryBrush);
            WeatherDrawHelper.DrawHorizonSunIcon(
                context,
                new Point(pad + iconSize * 0.48, pad + headerFt.Height * 0.50),
                iconSize,
                isSunrise: !showSunsetNext,
                sunBrush: secondaryBrush,
                lineBrush: secondaryBrush);
            context.DrawText(headerFt, new Point(pad + iconSize + 5.0 * s, pad));

            // Large event time
            var timeFt = WeatherDrawHelper.MakeText(FormatShortTime(primaryTime), 31.0 * s, FontWeight.Medium, primaryBrush);
            context.DrawText(timeFt, new Point(pad - 1.0 * s, pad + headerFt.Height + 1.0 * s));

            // Solar arc + horizon line spanning full card width
            var horizonY = h * 0.625;
            var amp = h * 0.145;
            IBrush horizonBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.52));

            if (hasSunTimes)
            {
                var sr = sunrise!.Value;
                var ss = sunset!.Value;
                var srHours = sr.Hour + sr.Minute / 60.0;
                var ssHours = ss.Hour + ss.Minute / 60.0;
                var solarNoon = (srHours + ssHours) * 0.5;
                var halfDay = Math.Max(1.0, (ssHours - srHours) * 0.5);

                // Offset baseline so curve crosses horizonY exactly at sunrise and sunset
                var cosAtSunrise = Math.Cos(Math.PI * halfDay / 12.0);
                var denom = Math.Max(0.25, 1.0 - cosAtSunrise);

                double EvalArcY(double hourOfDay)
                {
                    var cosVal = Math.Cos(2.0 * Math.PI * (hourOfDay - solarNoon) / 24.0);
                    var normalized = (cosVal - cosAtSunrise) / denom; // +1 at noon, 0 at sunrise/sunset, negative at night
                    return horizonY - normalized * amp;
                }

                var curveGeo = new StreamGeometry();
                using (var gc = curveGeo.Open())
                {
                    const int steps = 72;
                    for (var i = 0; i <= steps; i++)
                    {
                        var t = i / (double)steps;
                        var hr = t * 24.0;
                        var pt = new Point(t * w, EvalArcY(hr));
                        if (i == 0) gc.BeginFigure(pt, false);
                        else gc.LineTo(pt);
                    }
                    gc.EndFigure(false);
                }

                // Below-horizon (muted dark) stroke
                IBrush belowBrush = mode == VisualMode.FullColor
                    ? new SolidColorBrush(Color.FromArgb(0x52, 0x0C, 0x1E, 0x3A))
                    : new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.25));
                var belowPen = new Pen(belowBrush, 3.0 * s, lineCap: PenLineCap.Round);
                context.DrawGeometry(null, belowPen, curveGeo);

                // Above-horizon (bright translucent) stroke clipped above horizonY
                using (context.PushClip(new Rect(0, 0, w, horizonY)))
                {
                    IBrush aboveBrush = mode == VisualMode.FullColor
                        ? new SolidColorBrush(Color.FromArgb(0xB8, 0xE8, 0xF2, 0xFF))
                        : new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.85));
                    var abovePen = new Pen(aboveBrush, 3.2 * s, lineCap: PenLineCap.Round);
                    context.DrawGeometry(null, abovePen, curveGeo);
                }

                // Full-width horizon hairline
                context.DrawLine(new Pen(horizonBrush, Math.Max(0.85, 0.9 * s)), new Point(0, horizonY), new Point(w, horizonY));

                // Live sun position indicator along curve
                var nowHours = now.Hour + now.Minute / 60.0;
                var dotX = Math.Clamp((nowHours / 24.0) * w, 4.5 * s, w - 4.5 * s);
                var dotY = EvalArcY(nowHours);
                var dotCenter = new Point(dotX, dotY);
                var dotR = 4.2 * s;

                if (dotY <= horizonY)
                {
                    IBrush glowBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.32));
                    context.DrawEllipse(glowBrush, null, dotCenter, dotR * 2.0, dotR * 2.0);
                    context.DrawEllipse(primaryBrush, null, dotCenter, dotR, dotR);
                }
                else
                {
                    IBrush nightDotFill = mode == VisualMode.FullColor
                        ? new SolidColorBrush(Color.Parse("#1C2232"))
                        : new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.35));
                    context.DrawEllipse(nightDotFill, new Pen(primaryBrush, 1.3 * s), dotCenter, dotR, dotR);
                }
            }
            else
            {
                context.DrawLine(new Pen(horizonBrush, Math.Max(0.85, 0.9 * s)), new Point(0, horizonY), new Point(w, horizonY));
            }

            // Bottom opposite event label
            var footFt = WeatherDrawHelper.MakeText(secondaryText, 12.2 * s, FontWeight.SemiBold, secondaryBrush);
            context.DrawText(footFt, new Point(pad, h - pad - footFt.Height));
        }
    }

    private static string FormatShortTime(DateTime? dt) =>
        dt.HasValue ? $"{dt.Value.Hour:D2}:{dt.Value.Minute:D2}" : "--:--";

}
