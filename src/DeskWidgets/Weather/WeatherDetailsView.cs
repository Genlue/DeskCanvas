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
/// macOS 27 Weather Details 2×2 widget (详细信息):
/// Top-left city + arrow &amp; current temp, top-right weather glyph &amp; high/low,
/// and 4 aligned detail rows: 降水, 风, AQI, 体感温度.
/// </summary>
public sealed class WeatherDetailsView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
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
    private readonly DispatcherTimer refreshTimer;
    private CancellationTokenSource? fetchCts;
    private bool disposed;

    public WeatherDetailsView() : this(new WeatherModel()) { }

    public WeatherDetailsView(WeatherModel model)
    {
        this.model = model ?? new WeatherModel();
        var initialCity = !string.IsNullOrWhiteSpace(this.model.CityName)
            ? this.model.CityName
            : (WeatherService.ReadHostDefaultRegion()?.Name ?? "当前位置");
        snapshot = WeatherService.CreateFallbackSnapshot(initialCity);

        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(20) };
        refreshTimer.Tick += (_, _) => _ = FetchLiveAsync();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        refreshTimer.Start();
        _ = FetchLiveAsync();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        refreshTimer.Stop();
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

        var mode = WidgetHelper.ResolveVisualMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        if (mode == VisualMode.FullColor)
        {
            var bg = WeatherDrawHelper.BuildSkyBrush(snapshot.CurrentGlyph, snapshot.IsNight);
            context.DrawRectangle(bg, null, new RoundedRect(rect, radius));
        }

        var primaryColor = mode switch
        {
            VisualMode.FullColor => Colors.White,
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => WidgetHelper.ResolveMonoColor(this, Colors.White),
        };
        IBrush primaryBrush = new SolidColorBrush(primaryColor);
        IBrush valueBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.74));
        IBrush lowBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.62));

        var s = Math.Min(w, h) / 170.0;
        var pad = Math.Clamp(15.0 * s, 10.0, 20.0);

        // Top-left: City + arrow, then large current temp
        var cityFt = WeatherDrawHelper.MakeText(snapshot.CityName, 14.0 * s, FontWeight.SemiBold, primaryBrush);
        context.DrawText(cityFt, new Point(pad, pad));
        WeatherDrawHelper.DrawLocationArrow(
            context,
            new Point(pad + cityFt.Width + 4.0 * s, pad + (cityFt.Height - 9.0 * s) * 0.5),
            9.0 * s,
            primaryBrush);

        var tempFt = WeatherDrawHelper.MakeText($"{snapshot.CurrentTemp}°", 36.0 * s, FontWeight.Regular, primaryBrush);
        context.DrawText(tempFt, new Point(pad - 1.0 * s, pad + cityFt.Height - 4.0 * s));

        // Top-right: Weather glyph + high + low
        var glyphSize = 15.5 * s;
        WeatherDrawHelper.DrawWeatherGlyph(
            context,
            snapshot.CurrentGlyph,
            new Point(w - pad - glyphSize * 0.45, pad + glyphSize * 0.48),
            glyphSize,
            mode,
            primaryColor);

        var hiFt = WeatherDrawHelper.MakeText($"{snapshot.TodayHigh}°", 12.2 * s, FontWeight.SemiBold, primaryBrush);
        var loFt = WeatherDrawHelper.MakeText($"{snapshot.TodayLow}°", 12.2 * s, FontWeight.Medium, lowBrush);
        var hiY = pad + glyphSize + 1.0 * s;
        context.DrawText(hiFt, new Point(w - pad - hiFt.Width, hiY));
        context.DrawText(loFt, new Point(w - pad - loFt.Width, hiY + hiFt.Height - 1.5 * s));

        // 4 detail rows
        var beaufort = WeatherDrawHelper.WindKmhToBeaufort(snapshot.WindSpeedKmh);
        var aqiText = snapshot.Aqi.HasValue ? snapshot.Aqi.Value.ToString() : "--";
        (string Label, string Value)[] rows =
        [
            ("降水", string.IsNullOrWhiteSpace(snapshot.PrecipitationSummary) ? "10天内无降水" : snapshot.PrecipitationSummary),
            ("风", $"{beaufort} 级"),
            ("AQI", aqiText),
            ("体感温度", $"{snapshot.ApparentTemp}°"),
        ];

        var rowsTop = h * 0.475;
        var rowsBottom = h - pad + 1.0 * s;
        var rowStep = (rowsBottom - rowsTop) / rows.Length;
        var rowFontSize = 11.8 * s;

        for (var i = 0; i < rows.Length; i++)
        {
            var labelFt = WeatherDrawHelper.MakeText(rows[i].Label, rowFontSize, FontWeight.SemiBold, primaryBrush);
            var valFt = WeatherDrawHelper.MakeText(rows[i].Value, rowFontSize, FontWeight.Medium, valueBrush);
            var ry = rowsTop + i * rowStep + (rowStep - labelFt.Height) * 0.5;
            context.DrawText(labelFt, new Point(pad, ry));
            context.DrawText(valFt, new Point(w - pad - valFt.Width, ry));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        refreshTimer.Stop();
        fetchCts?.Cancel();
        fetchCts?.Dispose();
    }
}
