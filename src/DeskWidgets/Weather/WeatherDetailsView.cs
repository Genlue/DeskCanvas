using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Weather Details 2×2 widget (详细信息):
/// Top-left city + arrow &amp; current temp, top-right weather glyph &amp; high/low,
/// and 4 aligned detail rows: 降水, 风, AQI, 体感温度.
/// </summary>
public sealed class WeatherDetailsView : WeatherWidgetBase
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    public WeatherDetailsView() : this(new WeatherModel(), null) { }
    public WeatherDetailsView(WeatherModel model, IWidgetSession? session = null) : base(model, session) { }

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

        var unavail = snapshot.IsUnavailable;
        var tempFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.CurrentTemp}°", 36.0 * s, FontWeight.Regular, primaryBrush);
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

        var hiFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.TodayHigh}°", 12.2 * s, FontWeight.SemiBold, primaryBrush);
        var loFt = WeatherDrawHelper.MakeText(unavail ? "--°" : $"{snapshot.TodayLow}°", 12.2 * s, FontWeight.Medium, lowBrush);
        var hiY = pad + glyphSize + 1.0 * s;
        context.DrawText(hiFt, new Point(w - pad - hiFt.Width, hiY));
        context.DrawText(loFt, new Point(w - pad - loFt.Width, hiY + hiFt.Height - 1.5 * s));

        // 4 detail rows
        var windText = unavail ? "--" : $"{WeatherDrawHelper.WindKmhToBeaufort(snapshot.WindSpeedKmh)} 级";
        var aqiText = !unavail && snapshot.Aqi.HasValue ? snapshot.Aqi.Value.ToString() : "--";
        var feelsText = unavail ? "--°" : $"{snapshot.ApparentTemp}°";
        (string Label, string Value)[] rows =
        [
            ("降水", unavail || string.IsNullOrWhiteSpace(snapshot.PrecipitationSummary) ? "--" : snapshot.PrecipitationSummary),
            ("风", windText),
            ("AQI", aqiText),
            ("体感温度", feelsText),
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

}
