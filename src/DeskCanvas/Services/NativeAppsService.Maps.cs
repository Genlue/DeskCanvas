using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    private readonly SemaphoreSlim _mapsLock = new(1, 1);
    private static readonly HttpClient MapsHttp = CreateMapsHttpClient();

    private static HttpClient CreateMapsHttpClient()
    {
        var client = new HttpClient(DeskCanvas.Core.Services.ProxySettings.CreateHandler())
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0";
        var lang = CultureInfo.CurrentUICulture.Name;
        if (string.IsNullOrWhiteSpace(lang)) lang = "en-US";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskCanvas-Maps/{version} (Windows; NativeApp)");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd($"{lang},en;q=0.8");
        return client;
    }

    private static string MapsStatePath => Path.Combine(Const.ActiveProfileFolder, "maps_state.json");

    private static JsonObject CreateDefaultMapsState()
    {
        return new JsonObject
        {
            ["lastView"] = new JsonObject
            {
                ["lat"] = 39.9042,
                ["lon"] = 116.4074,
                ["zoom"] = 12,
                ["mode"] = "explore",
                ["regionTitle"] = "北京市 — 东城区",
            },
            ["favorites"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "fav-home",
                    ["name"] = "天安门广场",
                    ["subtitle"] = "北京市东城区",
                    ["category"] = "landmark",
                    ["lat"] = 39.9054,
                    ["lon"] = 116.3976,
                },
                new JsonObject
                {
                    ["id"] = "fav-bund",
                    ["name"] = "外滩",
                    ["subtitle"] = "上海市黄浦区中山东一路",
                    ["category"] = "park",
                    ["lat"] = 31.2397,
                    ["lon"] = 121.4906,
                },
                new JsonObject
                {
                    ["id"] = "fav-westlake",
                    ["name"] = "西湖风景名胜区",
                    ["subtitle"] = "浙江省杭州市西湖区",
                    ["category"] = "park",
                    ["lat"] = 30.2431,
                    ["lon"] = 120.1500,
                },
            },
            ["guides"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "guide-my-places",
                    ["name"] = "我的地点",
                    ["color"] = "#007AFF",
                    ["places"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["id"] = "gp-1",
                            ["name"] = "故宫博物院",
                            ["subtitle"] = "北京市东城区景山前街4号",
                            ["category"] = "landmark",
                            ["lat"] = 39.9163,
                            ["lon"] = 116.3972,
                        },
                        new JsonObject
                        {
                            ["id"] = "gp-2",
                            ["name"] = "三里屯太古里",
                            ["subtitle"] = "北京市朝阳区三里屯路19号",
                            ["category"] = "food",
                            ["lat"] = 39.9355,
                            ["lon"] = 116.4541,
                        },
                    },
                },
            },
            ["recents"] = new JsonArray(),
            ["pins"] = new JsonArray(),
        };
    }

    private async Task<JsonNode?> MapsGetStateAsync(CancellationToken ct)
    {
        await _mapsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(MapsStatePath))
            {
                var raw = await File.ReadAllTextAsync(MapsStatePath, ct).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonObject parsed)
                    return parsed;
            }
            return CreateDefaultMapsState();
        }
        catch
        {
            return CreateDefaultMapsState();
        }
        finally
        {
            _mapsLock.Release();
        }
    }

    private async Task<JsonNode?> MapsSaveStateAsync(JsonObject? @params, CancellationToken ct)
    {
        if (@params == null) return new JsonObject { ["ok"] = false };
        await _mapsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var payload = @params["state"] is JsonObject stateObj ? stateObj : @params;
            var json = payload.ToJsonString(WriteJsonOptions);
            await AtomicWriteTextAsync(MapsStatePath, json, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        finally
        {
            _mapsLock.Release();
        }
    }

    private async Task<JsonNode?> MapsSearchAsync(JsonObject? @params, CancellationToken ct)
    {
        var query = (@params?["query"]?.GetValue<string>() ?? string.Empty).Trim();
        var results = new JsonArray();
        if (string.IsNullOrWhiteSpace(query))
            return new JsonObject { ["results"] = results };

        try
        {
            var acceptLang = CultureInfo.CurrentUICulture.Name;
            if (string.IsNullOrWhiteSpace(acceptLang)) acceptLang = "en";
            var uri = new UriBuilder("https", "nominatim.openstreetmap.org")
            {
                Path = "/search",
                Query = $"format=json&addressdetails=1&accept-language={Uri.EscapeDataString(acceptLang)},en&limit=10&q={Uri.EscapeDataString(query)}",
            }.Uri;
            using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonArray arr)
                {
                    foreach (var node in arr)
                    {
                        if (node is not JsonObject item) continue;
                        var latStr = item["lat"]?.GetValue<string>();
                        var lonStr = item["lon"]?.GetValue<string>();
                        if (!double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                            !double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                            continue;

                        var display = item["display_name"]?.GetValue<string>() ?? query;
                        var name = item["name"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            var idx = display.IndexOf(',');
                            name = idx > 0 ? display[..idx].Trim() : display;
                        }
                        var cls = item["class"]?.GetValue<string>() ?? string.Empty;
                        var type = item["type"]?.GetValue<string>() ?? string.Empty;

                        results.Add(new JsonObject
                        {
                            ["id"] = item["place_id"]?.ToString() ?? Guid.NewGuid().ToString("N")[..8],
                            ["name"] = name,
                            ["subtitle"] = display,
                            ["category"] = MapOsmCategory(cls, type),
                            ["lat"] = lat,
                            ["lon"] = lon,
                        });
                    }
                }
            }
        }
        catch
        {
            // Return empty list gracefully when offline or rate-limited.
        }

        return new JsonObject { ["results"] = results };
    }

    private async Task<JsonNode?> MapsReverseAsync(JsonObject? @params, CancellationToken ct)
    {
        var lat = @params?["lat"]?.GetValue<double>() ?? 39.9042;
        var lon = @params?["lon"]?.GetValue<double>() ?? 116.4074;
        var inv = CultureInfo.InvariantCulture;

        try
        {
            var acceptLang = CultureInfo.CurrentUICulture.Name;
            if (string.IsNullOrWhiteSpace(acceptLang)) acceptLang = "en";
            var uri = new UriBuilder("https", "nominatim.openstreetmap.org")
            {
                Path = "/reverse",
                Query = $"format=json&zoom=14&addressdetails=1&accept-language={Uri.EscapeDataString(acceptLang)},en&lat={lat.ToString("F6", inv)}&lon={lon.ToString("F6", inv)}",
            }.Uri;
            using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonObject obj)
                {
                    var addr = obj["address"] as JsonObject;
                    var city = addr?["city"]?.GetValue<string>()
                               ?? addr?["town"]?.GetValue<string>()
                               ?? addr?["state"]?.GetValue<string>()
                               ?? addr?["county"]?.GetValue<string>()
                               ?? string.Empty;
                    var sub = addr?["suburb"]?.GetValue<string>()
                              ?? addr?["city_district"]?.GetValue<string>()
                              ?? addr?["borough"]?.GetValue<string>()
                              ?? addr?["country"]?.GetValue<string>()
                              ?? string.Empty;
                    var regionTitle = !string.IsNullOrWhiteSpace(city) && !string.IsNullOrWhiteSpace(sub) && !string.Equals(city, sub, StringComparison.Ordinal)
                        ? $"{city} — {sub}"
                        : (!string.IsNullOrWhiteSpace(city) ? city : sub);

                    var display = obj["display_name"]?.GetValue<string>() ?? $"{lat:F4}, {lon:F4}";
                    var name = obj["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        var idx = display.IndexOf(',');
                        name = idx > 0 ? display[..idx].Trim() : display;
                    }

                    return new JsonObject
                    {
                        ["ok"] = true,
                        ["name"] = name,
                        ["subtitle"] = display,
                        ["regionTitle"] = string.IsNullOrWhiteSpace(regionTitle) ? name : regionTitle,
                    };
                }
            }
        }
        catch
        {
            // Ignore transient reverse-geocode errors.
        }

        return new JsonObject
        {
            ["ok"] = false,
            ["name"] = "已标记位置",
            ["subtitle"] = $"{lat:F5}, {lon:F5}",
            ["regionTitle"] = $"{lat:F2}°, {lon:F2}°",
        };
    }

    private async Task<JsonNode?> MapsRouteAsync(JsonObject? @params, CancellationToken ct)
    {
        var fromLat = @params?["fromLat"]?.GetValue<double>() ?? 0;
        var fromLon = @params?["fromLon"]?.GetValue<double>() ?? 0;
        var toLat = @params?["toLat"]?.GetValue<double>() ?? 0;
        var toLon = @params?["toLon"]?.GetValue<double>() ?? 0;
        var mode = (@params?["mode"]?.GetValue<string>() ?? "driving").Trim().ToLowerInvariant();
        var profile = mode switch
        {
            "walking" => "foot",
            "cycling" => "bike",
            _ => "driving",
        };
        var inv = CultureInfo.InvariantCulture;

        try
        {
            var uri = new UriBuilder("https", "router.project-osrm.org")
            {
                Path = $"/route/v1/{profile}/{fromLon.ToString("F6", inv)},{fromLat.ToString("F6", inv)};{toLon.ToString("F6", inv)},{toLat.ToString("F6", inv)}",
                Query = "overview=full&geometries=geojson&steps=true",
            }.Uri;
            using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonObject obj &&
                    obj["routes"] is JsonArray routes &&
                    routes.Count > 0 &&
                    routes[0] is JsonObject route)
                {
                    var distanceMeters = route["distance"]?.GetValue<double>() ?? 0;
                    var durationSeconds = route["duration"]?.GetValue<double>() ?? 0;
                    var coordsOut = new JsonArray();
                    if (route["geometry"]?["coordinates"] is JsonArray coords)
                    {
                        foreach (var pt in coords)
                        {
                            if (pt is JsonArray pair && pair.Count >= 2)
                            {
                                coordsOut.Add(new JsonArray
                                {
                                    pair[1]?.GetValue<double>() ?? 0,
                                    pair[0]?.GetValue<double>() ?? 0,
                                });
                            }
                        }
                    }

                    var stepsOut = new JsonArray();
                    if (route["legs"] is JsonArray legs && legs.Count > 0 && legs[0]?["steps"] is JsonArray steps)
                    {
                        var limit = Math.Min(steps.Count, 24);
                        for (var i = 0; i < limit; i++)
                        {
                            if (steps[i] is not JsonObject step) continue;
                            var road = step["name"]?.GetValue<string>() ?? string.Empty;
                            var maneuver = step["maneuver"]?["type"]?.GetValue<string>() ?? string.Empty;
                            var modifier = step["maneuver"]?["modifier"]?.GetValue<string>() ?? string.Empty;
                            var dist = step["distance"]?.GetValue<double>() ?? 0;
                            stepsOut.Add(new JsonObject
                            {
                                ["instruction"] = FormatManeuverZh(maneuver, modifier, road),
                                ["distanceMeters"] = dist,
                            });
                        }
                    }

                    return new JsonObject
                    {
                        ["ok"] = true,
                        ["distanceMeters"] = distanceMeters,
                        ["durationSeconds"] = durationSeconds,
                        ["points"] = coordsOut,
                        ["steps"] = stepsOut,
                    };
                }
            }
        }
        catch
        {
            // Fall back to direct great-circle estimate below.
        }

        var straightMeters = HaversineMeters(fromLat, fromLon, toLat, toLon);
        var speedMps = profile switch { "foot" => 1.35, "bike" => 4.2, _ => 11.5 };
        return new JsonObject
        {
            ["ok"] = false,
            ["estimated"] = true,
            ["distanceMeters"] = straightMeters,
            ["durationSeconds"] = straightMeters / speedMps,
            ["points"] = new JsonArray
            {
                new JsonArray { fromLat, fromLon },
                new JsonArray { toLat, toLon },
            },
            ["steps"] = new JsonArray
            {
                new JsonObject
                {
                    ["instruction"] = "沿直线方向前往目的地（离线估算）",
                    ["distanceMeters"] = straightMeters,
                },
            },
        };
    }

    private async Task<JsonNode?> MapsWeatherBadgeAsync(JsonObject? @params, CancellationToken ct)
    {
        var lat = @params?["lat"]?.GetValue<double>() ?? 39.9042;
        var lon = @params?["lon"]?.GetValue<double>() ?? 116.4074;
        var inv = CultureInfo.InvariantCulture;

        try
        {
            var uri = new UriBuilder("https", "api.open-meteo.com")
            {
                Path = "/v1/forecast",
                Query = $"latitude={lat.ToString("F4", inv)}&longitude={lon.ToString("F4", inv)}&current=temperature_2m,weather_code&timezone=auto",
            }.Uri;
            using var resp = await WeatherHttp.GetAsync(uri, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonObject obj && obj["current"] is JsonObject cur)
                {
                    return new JsonObject
                    {
                        ["ok"] = true,
                        ["temp"] = Math.Round(cur["temperature_2m"]?.GetValue<double>() ?? 0),
                        ["code"] = cur["weather_code"]?.GetValue<int>() ?? 0,
                    };
                }
            }
        }
        catch
        {
            // Ignore transient weather badge errors.
        }

        return new JsonObject { ["ok"] = false };
    }

    private static string MapOsmCategory(string cls, string type)
    {
        if (cls is "amenity" && type is "restaurant" or "fast_food" or "food_court") return "food";
        if (cls is "amenity" && type is "cafe") return "coffee";
        if (cls is "leisure" or "natural" || type is "park" or "garden") return "park";
        if (cls is "railway" or "aeroway" or "public_transport") return "transit";
        if (cls is "tourism" or "historic") return "landmark";
        if (cls is "shop") return "shop";
        return "pin";
    }

    private static string FormatManeuverZh(string maneuver, string modifier, string road)
    {
        var dir = modifier switch
        {
            "left" => "左转",
            "slight left" => "向左前方行驶",
            "sharp left" => "向左后方转弯",
            "right" => "右转",
            "slight right" => "向右前方行驶",
            "sharp right" => "向右后方转弯",
            "uturn" => "掉头",
            _ => "直行",
        };
        var suffix = string.IsNullOrWhiteSpace(road) ? string.Empty : $"进入 {road}";
        return maneuver switch
        {
            "depart" => string.IsNullOrWhiteSpace(road) ? "出发" : $"从 {road} 出发",
            "arrive" => "到达目的地",
            "roundabout" or "rotary" => string.IsNullOrWhiteSpace(road) ? "驶入环岛" : $"经环岛进入 {road}",
            _ => $"{dir}{suffix}",
        };
    }

    private static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000.0;
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLon = (lon2 - lon1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}
