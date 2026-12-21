using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    // =========================================================================
    // 6. WEATHER (weather.*) — Open-Meteo Forecast + AQI + Pinned Cities
    // =========================================================================

    private static JsonObject ReadOrSeedWeatherState()
    {
        if (File.Exists(WeatherStatePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(WeatherStatePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }

        var defaultCities = new JsonArray();
        var defaultName = "上海";
        var defaultLat = 31.2304;
        var defaultLon = 121.4737;
        try
        {
            if (App.Services?.GetService(typeof(DeskCanvas.Core.Interfaces.IAppSettingsProvider)) is DeskCanvas.Core.Interfaces.IAppSettingsProvider provider
                && provider.Get().EffectiveDefaultRegion is { } reg)
            {
                defaultName = reg.Name;
                defaultLat = reg.Latitude;
                defaultLon = reg.Longitude;
            }
        }
        catch { }

        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-default",
            ["name"] = defaultName,
            ["region"] = "默认位置",
            ["latitude"] = defaultLat,
            ["longitude"] = defaultLon,
            ["isDefault"] = true,
        });
        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-beijing",
            ["name"] = "北京",
            ["region"] = "中国",
            ["latitude"] = 39.9042,
            ["longitude"] = 116.4074,
            ["isDefault"] = false,
        });
        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-tokyo",
            ["name"] = "东京",
            ["region"] = "日本",
            ["latitude"] = 35.6762,
            ["longitude"] = 139.6503,
            ["isDefault"] = false,
        });

        return new JsonObject
        {
            ["useFahrenheit"] = false,
            ["cities"] = defaultCities,
        };
    }

    private async Task<JsonNode?> WeatherGetStateAsync(CancellationToken ct)
    {
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedWeatherState(); }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherSetUnitAsync(JsonObject? @params, CancellationToken ct)
    {
        var useFahrenheit = Bool(@params, "useFahrenheit");
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            state["useFahrenheit"] = useFahrenheit;
            await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherAddCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = (Str(@params, "name") ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is required.");
        var region = Str(@params, "region") ?? string.Empty;
        var lat = @params?["latitude"] is JsonValue lv && lv.TryGetValue<double>(out var la) ? la : 31.2304;
        var lon = @params?["longitude"] is JsonValue lov && lov.TryGetValue<double>(out var lo) ? lo : 121.4737;

        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            var cities = state["cities"] as JsonArray ?? new JsonArray();
            state["cities"] = cities;
            var exists = cities.OfType<JsonObject>().Any(c =>
                string.Equals(Str(c, "name"), name, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                cities.Add(new JsonObject
                {
                    ["id"] = $"loc-{Guid.NewGuid():N}"[..14],
                    ["name"] = name,
                    ["region"] = region,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                    ["isDefault"] = false,
                });
                await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            }
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherRemoveCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id") ?? string.Empty;
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            if (state["cities"] is JsonArray cities)
            {
                for (int i = cities.Count - 1; i >= 0; i--)
                {
                    if (cities[i] is JsonObject o && string.Equals(Str(o, "id"), id, StringComparison.Ordinal))
                    {
                        cities.RemoveAt(i);
                        break;
                    }
                }
            }
            await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private static async Task<JsonNode?> WeatherSearchCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var query = (Str(@params, "query") ?? string.Empty).Trim();
        var results = new JsonArray();
        if (query.Length < 1) return new JsonObject { ["results"] = results };

        // Offline China place index first: resolves county-level districts (e.g. 郫都区)
        // that Open-Meteo's GeoNames geocoder only knows at prefecture-city granularity.
        foreach (var place in DeskCanvas.Runtime.ChinaPlaceIndex.Search(query, 8))
        {
            results.Add(new JsonObject
            {
                ["name"] = place.Name,
                ["region"] = place.RegionLabel,
                ["latitude"] = place.Latitude,
                ["longitude"] = place.Longitude,
            });
        }
        if (results.Count > 0) return new JsonObject { ["results"] = results };

        var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (string.IsNullOrWhiteSpace(lang)) lang = "en";
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=8&language={Uri.EscapeDataString(lang)}&format=json";
        using var resp = await WeatherHttp.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return new JsonObject { ["results"] = results };
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var admin1 = item.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? "" : "";
                var country = item.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
                var region = string.Join(" · ", new[] { admin1, country }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var lat = item.TryGetProperty("latitude", out var la) ? la.GetDouble() : 0;
                var lon = item.TryGetProperty("longitude", out var lo) ? lo.GetDouble() : 0;
                results.Add(new JsonObject
                {
                    ["name"] = name,
                    ["region"] = region,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                });
            }
        }
        return new JsonObject { ["results"] = results };
    }

    private static async Task<JsonNode?> WeatherFetchAsync(JsonObject? @params, CancellationToken ct)
    {
        var lat = @params?["latitude"] is JsonValue lv && lv.TryGetValue<double>(out var la) ? la : 31.2304;
        var lon = @params?["longitude"] is JsonValue lov && lov.TryGetValue<double>(out var lo) ? lo : 121.4737;
        var useFahrenheit = Bool(@params, "useFahrenheit");
        var tempUnit = useFahrenheit ? "fahrenheit" : "celsius";

        var forecastUrl = string.Create(
            CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={lat:F4}&longitude={lon:F4}&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,weather_code,surface_pressure,wind_speed_10m,wind_direction_10m&hourly=temperature_2m,weather_code,precipitation_probability,wind_speed_10m,uv_index,visibility&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,uv_index_max,precipitation_probability_max,precipitation_sum,wind_speed_10m_max&temperature_unit={tempUnit}&wind_speed_unit=kmh&timezone=auto&forecast_days=10");

        var aqiUrl = string.Create(
            CultureInfo.InvariantCulture,
            $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat:F4}&longitude={lon:F4}&current=us_aqi,pm2_5,pm10&timezone=auto");

        var forecastTask = WeatherHttp.GetStringAsync(forecastUrl, ct);
        var aqiTask = FetchOptionalStringAsync(aqiUrl, ct);
        await Task.WhenAll((Task)forecastTask, aqiTask).ConfigureAwait(false);

        var forecastNode = JsonNode.Parse(forecastTask.Result) as JsonObject ?? new JsonObject();
        JsonObject? aqiNode = null;
        if (!string.IsNullOrWhiteSpace(aqiTask.Result))
        {
            try { aqiNode = JsonNode.Parse(aqiTask.Result) as JsonObject; } catch { }
        }

        return new JsonObject
        {
            ["forecast"] = forecastNode,
            ["airQuality"] = aqiNode,
        };
    }

    private static async Task<string?> FetchOptionalStringAsync(string url, CancellationToken ct)
    {
        try { return await WeatherHttp.GetStringAsync(url, ct).ConfigureAwait(false); }
        catch { return null; }
    }

}
