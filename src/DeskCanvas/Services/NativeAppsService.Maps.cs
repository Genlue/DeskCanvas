using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    private static readonly HttpClient MapsBrowserHttp = CreateMapsBrowserHttpClient();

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

    // Baidu's web suggestion endpoint rejects the app's own UA; keep a browser-like client for
    // that one optional query-refinement request.
    private static HttpClient CreateMapsBrowserHttpClient()
    {
        var client = new HttpClient(DeskCanvas.Core.Services.ProxySettings.CreateHandler())
        {
            Timeout = TimeSpan.FromSeconds(4),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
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

        var found = new List<JsonObject>();
        try
        {
            // Photon (komoot) is reachable where Nominatim is blocked/throttled. For Chinese
            // queries, Baidu's web suggestions first rewrite "成都天府广场" into
            // "天府广场 成都市 青羊区" so Photon's prefix matching lands on the POI itself.
            var effectiveQuery = await RefineChineseSearchQueryAsync(query, ct).ConfigureAwait(false);
            found = await SearchPhotonAsync(effectiveQuery, ct).ConfigureAwait(false);
            if (found.Count == 0 && !string.Equals(effectiveQuery, query, StringComparison.Ordinal))
                found = await SearchPhotonAsync(query, ct).ConfigureAwait(false);
            if (found.Count == 0)
                found = await SearchNominatimAsync(query, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Return an empty list gracefully when every provider is unreachable.
        }

        foreach (var item in found)
            results.Add(item);

        return new JsonObject { ["results"] = results };
    }

    private static async Task<List<JsonObject>> SearchPhotonAsync(string query, CancellationToken ct)
    {
        var results = new List<JsonObject>();
        try
        {
            var uri = new UriBuilder("https://photon.komoot.io/api/")
            {
                Query = $"q={Uri.EscapeDataString(query)}&limit=10&lang=default",
            }.Uri;
            using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return results;
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (JsonNode.Parse(raw) is not JsonObject root || root["features"] is not JsonArray features)
                return results;

            var index = 0;
            foreach (var node in features)
            {
                if (node is not JsonObject feature) continue;
                if (feature["geometry"]?["coordinates"] is not JsonArray coords || coords.Count < 2) continue;
                if (!TryGetDouble(coords[1], out var lat) || !TryGetDouble(coords[0], out var lon)) continue;
                if (feature["properties"] is not JsonObject props) continue;

                var name = Str(props, "name");
                var street = Str(props, "street");
                var house = Str(props, "housenumber");
                if (string.IsNullOrWhiteSpace(name))
                {
                    if (!string.IsNullOrWhiteSpace(street))
                        name = string.IsNullOrWhiteSpace(house) ? street : $"{street}{house}";
                    else
                        name = Str(props, "city") ?? Str(props, "district") ?? query;
                }

                var subtitle = BuildPhotonSubtitle(props, name);
                var osmType = Str(props, "osm_type") ?? "ph";
                var osmId = Str(props, "osm_id") ?? index.ToString(CultureInfo.InvariantCulture);
                results.Add(new JsonObject
                {
                    ["id"] = $"{osmType}{osmId}",
                    ["name"] = name,
                    ["subtitle"] = string.IsNullOrWhiteSpace(subtitle) ? name : subtitle,
                    ["category"] = MapPhotonCategory(Str(props, "osm_key"), Str(props, "osm_value")),
                    ["lat"] = lat,
                    ["lon"] = lon,
                });
                index++;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Provider unavailable — let the caller try the next source.
        }
        return results;
    }

    private static async Task<List<JsonObject>> SearchNominatimAsync(string query, CancellationToken ct)
    {
        var results = new List<JsonObject>();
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
            if (!resp.IsSuccessStatusCode) return results;
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (JsonNode.Parse(raw) is not JsonArray arr) return results;

            foreach (var node in arr)
            {
                if (node is not JsonObject item) continue;
                if (!TryGetDouble(item["lat"], out var lat) || !TryGetDouble(item["lon"], out var lon)) continue;

                var display = Str(item, "display_name") ?? query;
                var name = Str(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    var idx = display.IndexOf(',');
                    name = idx > 0 ? display[..idx].Trim() : display;
                }
                var cls = Str(item, "class") ?? string.Empty;
                var type = Str(item, "type") ?? string.Empty;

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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Legacy provider unavailable.
        }
        return results;
    }

    private static bool TryGetDouble(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue jsonValue) return false;
        if (jsonValue.TryGetValue<double>(out value)) return true;
        if (jsonValue.TryGetValue<string>(out var text))
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        return false;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF') return true;
        }
        return false;
    }

    /// <summary>
    /// Rewrite a Chinese POI query through Baidu's public web suggestions so that Photon gets
    /// "name city district" instead of a raw "city + POI" string it handles poorly. Best-effort
    /// only: any failure returns the original query.
    /// </summary>
    private static async Task<string> RefineChineseSearchQueryAsync(string query, CancellationToken ct)
    {
        if (!ContainsCjk(query)) return query;
        try
        {
            var uri = new UriBuilder("https://map.baidu.com/su")
            {
                Query = $"wd={Uri.EscapeDataString(query)}&type=0&newmap=1&pc=1&cid=131",
            }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = new Uri("https://map.baidu.com/");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(1800));
            using var resp = await MapsBrowserHttp.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return query;
            var raw = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (JsonNode.Parse(raw) is not JsonObject obj ||
                obj["s"] is not JsonArray suggestions ||
                suggestions.Count == 0)
                return query;

            var first = suggestions[0]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(first)) return query;
            var parts = first.Split('$');
            if (parts.Length < 4) return query;

            var city = parts[0].Trim();
            var district = parts[1].Trim();
            var name = parts[3].Trim();
            if (string.IsNullOrWhiteSpace(name)) return query;

            var refined = string.Join(" ", new[] { name, city, district }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return string.IsNullOrWhiteSpace(refined) ? query : refined;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return query;
        }
    }

    private static string BuildPhotonSubtitle(JsonObject props, string name)
    {
        var parts = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            value = value.Trim();
            if (string.Equals(value, name, StringComparison.Ordinal)) return;
            if (parts.Contains(value, StringComparer.Ordinal)) return;
            parts.Add(value);
        }

        Add(Str(props, "state"));
        Add(Str(props, "city"));
        Add(Str(props, "county"));
        Add(Str(props, "district"));
        Add(Str(props, "locality"));
        var street = Str(props, "street");
        var house = Str(props, "housenumber");
        if (!string.IsNullOrWhiteSpace(street))
            Add(string.IsNullOrWhiteSpace(house) ? street : $"{street}{house}");
        return string.Join(" ", parts);
    }

    private static string MapPhotonCategory(string? osmKey, string? osmValue)
    {
        var key = (osmKey ?? string.Empty).ToLowerInvariant();
        var value = (osmValue ?? string.Empty).ToLowerInvariant();
        if (key == "amenity" && value == "cafe") return "coffee";
        if (key == "amenity" && value is "restaurant" or "fast_food" or "food_court" or "bar" or "pub" or "bakery" or "ice_cream" or "canteen")
            return "food";
        if (key is "leisure" or "natural" ||
            (key == "landuse" && value is "grass" or "forest" or "meadow" or "recreation_ground") ||
            (key == "tourism" && value == "camp_site"))
            return "park";
        if (key is "railway" or "aeroway" or "public_transport" ||
            (key == "highway" && value == "bus_stop") ||
            (key == "building" && value == "train_station"))
            return "transit";
        if (key is "tourism" or "historic" ||
            (key == "place" && value is "square" or "city" or "town" or "village"))
            return "landmark";
        if (key == "shop") return "shop";
        return "pin";
    }

    private async Task<JsonNode?> MapsReverseAsync(JsonObject? @params, CancellationToken ct)
    {
        var lat = @params?["lat"]?.GetValue<double>() ?? 39.9042;
        var lon = @params?["lon"]?.GetValue<double>() ?? 116.4074;

        try
        {
            var viaPhoton = await ReversePhotonAsync(lat, lon, ct).ConfigureAwait(false);
            if (viaPhoton != null) return viaPhoton;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Try the legacy provider below.
        }

        try
        {
            var viaNominatim = await ReverseNominatimAsync(lat, lon, ct).ConfigureAwait(false);
            if (viaNominatim != null) return viaNominatim;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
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

    private static async Task<JsonObject?> ReversePhotonAsync(double lat, double lon, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var uri = new UriBuilder("https://photon.komoot.io/reverse")
        {
            Query = $"lat={lat.ToString("F6", inv)}&lon={lon.ToString("F6", inv)}&limit=1&lang=default",
        }.Uri;
        using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (JsonNode.Parse(raw) is not JsonObject root ||
            root["features"] is not JsonArray features ||
            features.Count == 0 ||
            features[0] is not JsonObject feature ||
            feature["properties"] is not JsonObject props)
            return null;

        var street = Str(props, "street");
        var house = Str(props, "housenumber");
        var name = Str(props, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            if (!string.IsNullOrWhiteSpace(street))
                name = string.IsNullOrWhiteSpace(house) ? street : $"{street}{house}";
            else
                name = Str(props, "city") ?? Str(props, "district") ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(name)) return null;

        var subtitle = BuildPhotonSubtitle(props, name);
        if (string.IsNullOrWhiteSpace(subtitle))
            subtitle = $"{lat.ToString("F5", inv)}, {lon.ToString("F5", inv)}";

        var city = Str(props, "city") ?? Str(props, "town") ?? Str(props, "village") ?? string.Empty;
        var state = Str(props, "state") ?? string.Empty;
        var district = Str(props, "district") ?? Str(props, "county") ?? Str(props, "locality") ?? string.Empty;
        var regionTitle = !string.IsNullOrWhiteSpace(city) && !string.IsNullOrWhiteSpace(district) &&
                          !string.Equals(city, district, StringComparison.Ordinal)
            ? $"{city} — {district}"
            : (!string.IsNullOrWhiteSpace(city) ? city : (!string.IsNullOrWhiteSpace(district) ? district : state));

        return new JsonObject
        {
            ["ok"] = true,
            ["name"] = name,
            ["subtitle"] = subtitle,
            ["regionTitle"] = string.IsNullOrWhiteSpace(regionTitle) ? name : regionTitle,
        };
    }

    private static async Task<JsonObject?> ReverseNominatimAsync(double lat, double lon, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var acceptLang = CultureInfo.CurrentUICulture.Name;
        if (string.IsNullOrWhiteSpace(acceptLang)) acceptLang = "en";
        var uri = new UriBuilder("https", "nominatim.openstreetmap.org")
        {
            Path = "/reverse",
            Query = $"format=json&zoom=14&addressdetails=1&accept-language={Uri.EscapeDataString(acceptLang)},en&lat={lat.ToString("F6", inv)}&lon={lon.ToString("F6", inv)}",
        }.Uri;
        using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (JsonNode.Parse(raw) is not JsonObject obj) return null;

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

        // FOSSGIS' public OSRM instances (routing.openstreetmap.de) are reachable in mainland
        // China where router.project-osrm.org is not; try them first and keep the demo server
        // as a secondary fallback.
        var providers = mode switch
        {
            "walking" => new[]
            {
                ("https://routing.openstreetmap.de/routed-foot", "foot", 7000),
                ("https://router.project-osrm.org", "foot", 5000),
            },
            "cycling" => new[]
            {
                ("https://routing.openstreetmap.de/routed-bike", "bike", 7000),
                ("https://router.project-osrm.org", "bike", 5000),
            },
            _ => new[]
            {
                ("https://routing.openstreetmap.de/routed-car", "driving", 7000),
                ("https://router.project-osrm.org", "driving", 5000),
            },
        };

        foreach (var (hostRoot, routeProfile, timeoutMs) in providers)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(timeoutMs);
                var result = await FetchOsrmRouteAsync(hostRoot, routeProfile, fromLat, fromLon, toLat, toLon, timeout.Token)
                    .ConfigureAwait(false);
                if (result != null) return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Try the next provider.
            }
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

    private static async Task<JsonObject?> FetchOsrmRouteAsync(
        string hostRoot, string profile, double fromLat, double fromLon, double toLat, double toLon, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var uri = new UriBuilder($"{hostRoot}/route/v1/{profile}/{fromLon.ToString("F6", inv)},{fromLat.ToString("F6", inv)};{toLon.ToString("F6", inv)},{toLat.ToString("F6", inv)}")
        {
            Query = "overview=full&geometries=geojson&steps=true",
        }.Uri;
        using var resp = await MapsHttp.GetAsync(uri, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (JsonNode.Parse(raw) is not JsonObject obj ||
            obj["routes"] is not JsonArray routes ||
            routes.Count == 0 ||
            routes[0] is not JsonObject route)
            return null;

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
        if (coordsOut.Count == 0) return null;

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
