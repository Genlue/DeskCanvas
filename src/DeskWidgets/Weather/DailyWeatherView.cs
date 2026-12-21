using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Daily Weather Forecast 2×2 widget (每日天气预报):
/// Compact city header, current temperature, today's high/low, and 4-day daily forecast rows.
/// </summary>
public sealed class DailyWeatherView : WeatherWidgetBase
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    public DailyWeatherView() : this(new WeatherModel(), null) { }
    public DailyWeatherView(WeatherModel model, IWidgetSession? session = null) : base(model, session) { }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        if (mode == VisualMode.FullColor)
        {
            var bg = WeatherForecastView.BuildSkyBrush(snapshot.CurrentGlyph, snapshot.IsNight);
            context.FillRectangle(bg, rect);
        }

        var primaryColor = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => Colors.White,
        };
        var primaryBrush = new SolidColorBrush(primaryColor);
        var secondaryBrush = new SolidColorBrush(WidgetHelper.WithAlpha(primaryColor, 0.72));

        var pad = Math.Clamp(w * 0.082, 12, 18);

        var cityFt = WeatherForecastView.MakeText(snapshot.CityName, 13.0, FontWeight.SemiBold, primaryBrush);
        WeatherForecastView.DrawShadowedText(context, cityFt, new Point(pad, pad), mode);
        WeatherForecastView.DrawLocationArrow(context, new Point(pad + cityFt.Width + 4, pad + 3.5), 9.0, primaryBrush);

        var unavail = snapshot.IsUnavailable;
        var tempFt = WeatherForecastView.MakeText(unavail ? "--°" : $"{snapshot.CurrentTemp}°", 36.0, FontWeight.Light, primaryBrush);
        WeatherForecastView.DrawShadowedText(context, tempFt, new Point(pad - 1, pad + 16), mode);

        var rightX = w - pad;
        WeatherForecastView.DrawWeatherGlyph(context, snapshot.CurrentGlyph, new Point(rightX - 11, pad + 8), 16, mode, primaryColor);

        var hiFt = WeatherForecastView.MakeText(unavail ? "--°" : $"{snapshot.TodayHigh}°", 12.5, FontWeight.SemiBold, primaryBrush);
        WeatherForecastView.DrawShadowedText(context, hiFt, new Point(rightX - hiFt.Width, pad + 21), mode);

        var loFt = WeatherForecastView.MakeText(unavail ? "--°" : $"{snapshot.TodayLow}°", 12.0, FontWeight.Medium, secondaryBrush);
        WeatherForecastView.DrawShadowedText(context, loFt, new Point(rightX - loFt.Width, pad + 37), mode);

        var listTop = pad + 64;
        var rows = Math.Min(4, snapshot.Daily.Count);
        if (rows == 0)
        {
            var msgFt = WeatherForecastView.MakeText(snapshot.ErrorMessage ?? "暂无数据", 12.0, FontWeight.Medium, secondaryBrush);
            WeatherForecastView.DrawShadowedText(context, msgFt, new Point(pad, listTop + 8), mode);
            return;
        }
        var availH = Math.Max(40, h - listTop - pad);
        var rowH = availH / Math.Max(1, rows);

        for (var i = 0; i < rows; i++)
        {
            var d = snapshot.Daily[i];
            var cy = listTop + rowH * i + rowH * 0.5;

            var dayFt = WeatherForecastView.MakeText(d.DayLabel, 12.0, FontWeight.SemiBold, primaryBrush);
            WeatherForecastView.DrawShadowedText(context, dayFt, new Point(pad, cy - dayFt.Height * 0.5), mode);

            WeatherForecastView.DrawWeatherGlyph(context, d.Glyph, new Point(pad + 44, cy), 15, mode, primaryColor);

            var dHiFt = WeatherForecastView.MakeText($"{d.High}°", 12.5, FontWeight.SemiBold, primaryBrush);
            WeatherForecastView.DrawShadowedText(context, dHiFt, new Point(rightX - dHiFt.Width, cy - dHiFt.Height * 0.5), mode);

            var dLoFt = WeatherForecastView.MakeText($"{d.Low}", 12.0, FontWeight.Medium, secondaryBrush);
            WeatherForecastView.DrawShadowedText(context, dLoFt, new Point(rightX - 28 - dLoFt.Width, cy - dLoFt.Height * 0.5), mode);
        }
    }

}
