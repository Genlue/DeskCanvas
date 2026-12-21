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
/// macOS 27 Sunrise &amp; Sunset 2×2 widget (日出与日落):
/// Sky gradient, sunrise/sunset header icon + next event label, large tabular event time,
/// full-width sinusoidal solar arc with horizon line and live sun position dot,
/// and opposite event footer.
/// </summary>
public sealed class SunriseSunsetView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans = [(2, 2)];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private WeatherModel model;
    private WeatherSnapshot snapshot;
    private readonly DispatcherTimer weatherTimer;
    private readonly DispatcherTimer clockTimer;
    private CancellationTokenSource? fetchCts;
    private bool disposed;

    public SunriseSunsetView() : this(new WeatherModel()) { }

    public SunriseSunsetView(WeatherModel model)
    {
        this.model = model ?? new WeatherModel();
        var initialCity = !string.IsNullOrWhiteSpace(this.model.CityName)
            ? this.model.CityName
            : (WeatherService.ReadHostDefaultRegion()?.Name ?? "当前位置");
        snapshot = WeatherService.CreateFallbackSnapshot(initialCity);

        weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        weatherTimer.Tick += (_, _) => _ = FetchLiveAsync();

        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        clockTimer.Tick += (_, _) => InvalidateVisual();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        weatherTimer.Start();
        clockTimer.Start();
        _ = FetchLiveAsync();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        weatherTimer.Stop();
        clockTimer.Stop();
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
        _ = FetchLiveAsync();
        InvalidateVisual();
    }

    private async Task FetchLiveAsync()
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

        var now = DateTime.Now;
        var today = now.Date;
        var sunrise = snapshot.TodaySunrise ?? today.AddHours(7).AddMinutes(22);
        var sunset = snapshot.TodaySunset ?? today.AddHours(18).AddMinutes(23);
        var nextSunrise = snapshot.TomorrowSunrise ?? sunrise.AddDays(1);

        var isDaytime = now >= sunrise && now < sunset;
        var showSunsetNext = now < sunset;

        var primaryLabel = showSunsetNext ? "日落" : "日出";
        var primaryTime = showSunsetNext ? sunset : (now < sunrise ? sunrise : nextSunrise);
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
            var srHours = sunrise.Hour + sunrise.Minute / 60.0;
            var ssHours = sunset.Hour + sunset.Minute / 60.0;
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
            IBrush horizonBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.52));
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

            // Bottom opposite event label
            var footFt = WeatherDrawHelper.MakeText(secondaryText, 12.2 * s, FontWeight.SemiBold, secondaryBrush);
            context.DrawText(footFt, new Point(pad, h - pad - footFt.Height));
        }
    }

    private static string FormatShortTime(DateTime dt) =>
        dt.Hour >= 10 ? $"{dt.Hour}:{dt.Minute:D2}" : $"{dt.Hour}:{dt.Minute:D2}";

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        weatherTimer.Stop();
        clockTimer.Stop();
        fetchCts?.Cancel();
        fetchCts?.Dispose();
    }
}
