using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using DeskWidgets.Models;

namespace DeskWidgets.Services;

public enum WeatherGlyphKind
{
    Sunny,
    PartlyCloudy,
    Cloudy,
    Rain,
    Snow,
    Storm,
    Fog,
    Sunset,
    Sunrise,
}

public sealed record HourlyPoint(
    string Label,
    int Temp,
    WeatherGlyphKind Glyph,
    bool IsSunEvent = false);

public sealed record DailyPoint(
    string DayLabel,
    int Low,
    int High,
    WeatherGlyphKind Glyph);

public sealed record WeatherSnapshot(
    string CityName,
    int CurrentTemp,
    int TodayHigh,
    int TodayLow,
    string ConditionText,
    WeatherGlyphKind CurrentGlyph,
    bool IsNight,
    IReadOnlyList<HourlyPoint> Hourly,
    IReadOnlyList<DailyPoint> Daily,
    int ApparentTemp = 0,
    double WindSpeedKmh = 0.0,
    string PrecipitationSummary = "--",
    int? Aqi = null,
    DateTime? TodaySunrise = null,
    DateTime? TodaySunset = null,
    DateTime? TomorrowSunrise = null,
    double Latitude = 0.0,
    double Longitude = 0.0,
    int? UtcOffsetSeconds = null,
    bool IsUnavailable = false,
    string? ErrorMessage = null);

internal sealed class WeatherService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    static WeatherService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCanvas-DeskWidgets/1.0");
    }

    public static DeskCanvas.Core.Models.Settings.DefaultRegion? ReadHostDefaultRegion()
    {
        try
        {
            var provider = DeskCanvas.App.Services?.GetService(typeof(DeskCanvas.Core.Interfaces.IAppSettingsProvider))
                as DeskCanvas.Core.Interfaces.IAppSettingsProvider;
            return provider?.Get().EffectiveDefaultRegion;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<WeatherSnapshot> FetchAsync(WeatherModel model, CancellationToken ct)
    {
        try
        {
            double lat;
            double lon;
            string city = (model.CityName ?? string.Empty).Trim();

            if (!string.IsNullOrWhiteSpace(city))
            {
                var geo = await GeocodeCityAsync(city, ct);
                lat = geo.Lat;
                lon = geo.Lon;
                city = geo.Name;
            }
            else if (model.Latitude.HasValue && model.Longitude.HasValue)
            {
                lat = model.Latitude.Value;
                lon = model.Longitude.Value;
                city = "当前位置";
            }
            else if (ReadHostDefaultRegion() is { } defaultRegion)
            {
                lat = defaultRegion.Latitude;
                lon = defaultRegion.Longitude;
                city = defaultRegion.Name;
            }
            else
            {
                var ip = await ResolveIpLocationAsync(ct);
                lat = ip.Lat;
                lon = ip.Lon;
                city = ip.City;
            }

            var tempUnit = model.UseFahrenheit ? "fahrenheit" : "celsius";
            var url = string.Create(
                CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat:F4}&longitude={lon:F4}&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m&hourly=temperature_2m,weather_code&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,precipitation_sum,precipitation_probability_max&temperature_unit={tempUnit}&timezone=auto&forecast_days=10");

            var aqiTask = FetchAqiAsync(lat, lon, ct);
            using var resp = await Http.GetAsync(url, ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var utcOffsetSeconds = root.TryGetProperty("utc_offset_seconds", out var offsetEl) && offsetEl.ValueKind == JsonValueKind.Number
                ? offsetEl.GetInt32()
                : (int?)null;

            var cur = root.GetProperty("current");
            var curTemp = (int)Math.Round(cur.GetProperty("temperature_2m").GetDouble());
            var apparentTemp = cur.TryGetProperty("apparent_temperature", out var appEl)
                ? (int)Math.Round(appEl.GetDouble())
                : curTemp;
            var windKmh = cur.TryGetProperty("wind_speed_10m", out var windEl) ? windEl.GetDouble() : 0.0;
            var curCode = cur.GetProperty("weather_code").GetInt32();
            var isDay = cur.TryGetProperty("is_day", out var dayProp) && dayProp.GetInt32() == 1;

            var dailyEl = root.GetProperty("daily");
            var dTimes = dailyEl.GetProperty("time");
            var dCodes = dailyEl.GetProperty("weather_code");
            var dMax = dailyEl.GetProperty("temperature_2m_max");
            var dMin = dailyEl.GetProperty("temperature_2m_min");
            var dSunrise = dailyEl.GetProperty("sunrise");
            var dSunset = dailyEl.GetProperty("sunset");

            var todayHigh = dMax.GetArrayLength() > 0 ? (int)Math.Round(dMax[0].GetDouble()) : curTemp + 2;
            var todayLow = dMin.GetArrayLength() > 0 ? (int)Math.Round(dMin[0].GetDouble()) : curTemp - 4;

            DateTime? todaySunrise = ParseDailyTime(dSunrise, 0);
            DateTime? todaySunset = ParseDailyTime(dSunset, 0);
            DateTime? tomorrowSunrise = ParseDailyTime(dSunrise, 1);

            var precipSummary = BuildPrecipitationSummary(dailyEl, dTimes);

            var dailyList = new List<DailyPoint>(8);
            for (var i = 0; i < Math.Min(8, dTimes.GetArrayLength()); i++)
            {
                var dateStr = dTimes[i].GetString() ?? "";
                var dayLbl = FormatChineseWeekday(dateStr, i);
                var code = dCodes[i].GetInt32();
                var hi = (int)Math.Round(dMax[i].GetDouble());
                var lo = (int)Math.Round(dMin[i].GetDouble());
                dailyList.Add(new DailyPoint(dayLbl, lo, hi, MapGlyph(code)));
            }

            var hourlyEl = root.GetProperty("hourly");
            var hTimes = hourlyEl.GetProperty("time");
            var hTemps = hourlyEl.GetProperty("temperature_2m");
            var hCodes = hourlyEl.GetProperty("weather_code");

            var now = utcOffsetSeconds.HasValue
                ? DateTime.UtcNow.AddSeconds(utcOffsetSeconds.Value)
                : DateTime.Now;
            // Fetch the next 24 hours (crossing midnight when near the end of the day) so the
            // medium 4×2 forecast card can scroll a full day's hourly strip horizontally.
            const int hourlyTargetCount = 24;
            var hourlyList = new List<HourlyPoint>(hourlyTargetCount);
            var insertedSunset = false;

            for (var i = 0; i < hTimes.GetArrayLength() && hourlyList.Count < hourlyTargetCount; i++)
            {
                if (!DateTime.TryParse(hTimes[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    continue;
                if (dt < new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0))
                    continue;

                if (!insertedSunset && todaySunset.HasValue && todaySunset.Value > now &&
                    dt > todaySunset.Value && hourlyList.Count > 0 && hourlyList.Count < hourlyTargetCount)
                {
                    var sunsetTemp = (int)Math.Round(hTemps[i].GetDouble());
                    hourlyList.Add(new HourlyPoint(
                        todaySunset.Value.ToString("HH:mm", CultureInfo.InvariantCulture),
                        sunsetTemp,
                        WeatherGlyphKind.Sunset,
                        IsSunEvent: true));
                    insertedSunset = true;
                    if (hourlyList.Count >= hourlyTargetCount) break;
                }

                var lbl = $"{dt.Hour:D2}时";
                var temp = (int)Math.Round(hTemps[i].GetDouble());
                var code = hCodes[i].GetInt32();
                hourlyList.Add(new HourlyPoint(lbl, temp, MapGlyph(code)));
            }

            var aqi = await aqiTask;

            return new WeatherSnapshot(
                CityName: city,
                CurrentTemp: curTemp,
                TodayHigh: todayHigh,
                TodayLow: todayLow,
                ConditionText: MapConditionZh(curCode),
                CurrentGlyph: MapGlyph(curCode),
                IsNight: !isDay,
                Hourly: hourlyList,
                Daily: dailyList,
                ApparentTemp: apparentTemp,
                WindSpeedKmh: windKmh,
                PrecipitationSummary: precipSummary,
                Aqi: aqi,
                TodaySunrise: todaySunrise,
                TodaySunset: todaySunset,
                TomorrowSunrise: tomorrowSunrise,
                Latitude: lat,
                Longitude: lon,
                UtcOffsetSeconds: utcOffsetSeconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var fallbackCity = string.IsNullOrWhiteSpace(model.CityName) ? "当前位置" : model.CityName.Trim();
            var reason = ex is InvalidOperationException && !string.IsNullOrWhiteSpace(ex.Message)
                ? ex.Message
                : "暂无天气数据";
            return CreateUnavailableSnapshot(fallbackCity, reason);
        }
    }

    private static DateTime? ParseDailyTime(JsonElement arr, int index)
    {
        if (arr.GetArrayLength() > index &&
            DateTime.TryParse(arr[index].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        return null;
    }

    private static string BuildPrecipitationSummary(JsonElement dailyEl, JsonElement dTimes)
    {
        try
        {
            var hasSum = dailyEl.TryGetProperty("precipitation_sum", out var pSum);
            var hasProb = dailyEl.TryGetProperty("precipitation_probability_max", out var pProb);
            var days = dTimes.GetArrayLength();

            for (var i = 0; i < days; i++)
            {
                var sum = hasSum && i < pSum.GetArrayLength() && pSum[i].ValueKind == JsonValueKind.Number
                    ? pSum[i].GetDouble()
                    : 0.0;
                var prob = hasProb && i < pProb.GetArrayLength() && pProb[i].ValueKind == JsonValueKind.Number
                    ? pProb[i].GetInt32()
                    : 0;

                if (sum >= 0.5 || prob >= 40)
                {
                    if (i == 0)
                        return sum >= 0.5 ? $"今日 {sum:F1} mm" : $"今日 {prob}%";
                    if (i == 1)
                        return "明天有降水";
                    var lbl = FormatChineseWeekday(dTimes[i].GetString() ?? "", i);
                    return $"{lbl}有降水";
                }
            }
            return $"{Math.Max(1, days)}天内无降水";
        }
        catch
        {
            return "--";
        }
    }

    private static async Task<int?> FetchAqiAsync(double lat, double lon, CancellationToken ct)
    {
        try
        {
            var url = string.Create(
                CultureInfo.InvariantCulture,
                $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat:F4}&longitude={lon:F4}&current=us_aqi");
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("current", out var cur) &&
                cur.TryGetProperty("us_aqi", out var aqiEl) &&
                aqiEl.ValueKind == JsonValueKind.Number)
            {
                return (int)Math.Round(aqiEl.GetDouble());
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }
        return null;
    }

    private static async Task<(double Lat, double Lon, string Name)> GeocodeCityAsync(string city, CancellationToken ct)
    {
        // Prefer the offline China place index so county-level districts (e.g. 郫都区) resolve.
        if (DeskCanvas.Runtime.ChinaPlaceIndex.FindBest(city) is { } local)
            return (local.Latitude, local.Longitude, local.Name);

        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=zh&format=json";
        using var resp = await Http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
        {
            var first = results[0];
            return (
                first.GetProperty("latitude").GetDouble(),
                first.GetProperty("longitude").GetDouble(),
                first.TryGetProperty("name", out var n) ? (n.GetString() ?? city) : city);
        }
        throw new InvalidOperationException($"未找到城市：{city}");
    }

    private static async Task<(double Lat, double Lon, string City)> ResolveIpLocationAsync(CancellationToken ct)
    {
        using var resp = await Http.GetAsync("https://ipwho.is/?lang=zh-CN", ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("success", out var okEl) && okEl.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException("定位失败");

        if (root.TryGetProperty("latitude", out var latEl) && latEl.ValueKind == JsonValueKind.Number &&
            root.TryGetProperty("longitude", out var lonEl) && lonEl.ValueKind == JsonValueKind.Number)
        {
            var city = root.TryGetProperty("city", out var cityEl) ? cityEl.GetString() : null;
            return (latEl.GetDouble(), lonEl.GetDouble(), string.IsNullOrWhiteSpace(city) ? "当前位置" : city);
        }
        throw new InvalidOperationException("定位失败");
    }

    private static string FormatChineseWeekday(string isoDate, int index)
    {
        if (DateTime.TryParse(isoDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return dt.DayOfWeek switch
            {
                DayOfWeek.Monday => "周一",
                DayOfWeek.Tuesday => "周二",
                DayOfWeek.Wednesday => "周三",
                DayOfWeek.Thursday => "周四",
                DayOfWeek.Friday => "周五",
                DayOfWeek.Saturday => "周六",
                _ => "周日",
            };
        }
        return index == 0 ? "今天" : $"第{index + 1}天";
    }

    private static WeatherGlyphKind MapGlyph(int wmoCode) => wmoCode switch
    {
        0 => WeatherGlyphKind.Sunny,
        1 or 2 => WeatherGlyphKind.PartlyCloudy,
        3 => WeatherGlyphKind.Cloudy,
        45 or 48 => WeatherGlyphKind.Fog,
        51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => WeatherGlyphKind.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherGlyphKind.Snow,
        95 or 96 or 99 => WeatherGlyphKind.Storm,
        _ => WeatherGlyphKind.Cloudy,
    };

    private static string MapConditionZh(int wmoCode) => wmoCode switch
    {
        0 => "晴",
        1 => "大部晴朗",
        2 => "大部多云",
        3 => "阴",
        45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨",
        56 or 57 => "冻毛毛雨",
        61 or 63 or 65 or 80 or 81 or 82 => "小雨",
        66 or 67 => "冻雨",
        71 or 73 or 75 or 85 or 86 => "降雪",
        77 => "米雪",
        95 or 96 or 99 => "雷阵雨",
        _ => "大部多云",
    };

    public static WeatherSnapshot CreateUnavailableSnapshot(string city, string errorMessage = "暂无数据") =>
        new(
            CityName: string.IsNullOrWhiteSpace(city) ? "当前位置" : city,
            CurrentTemp: 0,
            TodayHigh: 0,
            TodayLow: 0,
            ConditionText: errorMessage,
            CurrentGlyph: WeatherGlyphKind.Cloudy,
            IsNight: false,
            Hourly: [],
            Daily: [],
            ApparentTemp: 0,
            WindSpeedKmh: 0.0,
            PrecipitationSummary: "--",
            Aqi: null,
            TodaySunrise: null,
            TodaySunset: null,
            TomorrowSunrise: null,
            Latitude: 0.0,
            Longitude: 0.0,
            UtcOffsetSeconds: null,
            IsUnavailable: true,
            ErrorMessage: errorMessage);

    public static WeatherSnapshot CreateFallbackSnapshot(string city)
    {
        var today = DateTime.Today;
        return new WeatherSnapshot(
            CityName: city,
            CurrentTemp: 6,
            TodayHigh: 9,
            TodayLow: 3,
            ConditionText: "大部多云",
            CurrentGlyph: WeatherGlyphKind.Cloudy,
            IsNight: true,
            Hourly:
            [
                new("16时", 9, WeatherGlyphKind.PartlyCloudy),
                new("17时", 9, WeatherGlyphKind.PartlyCloudy),
                new("18时", 7, WeatherGlyphKind.Cloudy),
                new("18:23", 6, WeatherGlyphKind.Sunset, IsSunEvent: true),
                new("19时", 5, WeatherGlyphKind.Cloudy),
                new("20时", 4, WeatherGlyphKind.Cloudy),
            ],
            Daily:
            [
                new("周一", 2, 9, WeatherGlyphKind.PartlyCloudy),
                new("周二", 1, 9, WeatherGlyphKind.Cloudy),
                new("周三", 2, 10, WeatherGlyphKind.Sunny),
                new("周四", 4, 10, WeatherGlyphKind.Cloudy),
                new("周五", 4, 9, WeatherGlyphKind.Cloudy),
                new("周六", 2, 10, WeatherGlyphKind.Sunny),
                new("周日", 1, 8, WeatherGlyphKind.Sunny),
                new("周一", 0, 8, WeatherGlyphKind.Cloudy),
            ],
            ApparentTemp: 5,
            WindSpeedKmh: 4.0,
            PrecipitationSummary: "10天内无降水",
            Aqi: 74,
            TodaySunrise: today.AddHours(7).AddMinutes(22),
            TodaySunset: today.AddHours(18).AddMinutes(23),
            TomorrowSunrise: today.AddDays(1).AddHours(7).AddMinutes(22),
            Latitude: 30.8086,
            Longitude: 103.8878);
    }
}
