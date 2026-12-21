using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskCanvas.Core.Services;

namespace DeskWidgets.Services;

internal sealed record LocationResult(
    bool Success,
    double Latitude,
    double Longitude,
    string? City,
    string? FormattedAddress,
    string? ErrorMessage);

/// <summary>
/// Lightweight IP-based coarse geolocation (no API key required).
/// Primary: ip-api.com (Chinese city names via lang=zh-CN); fallback: ipwho.is.
/// </summary>
internal static class GeoLocationService
{
    private static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var client = ProxySettings.CreateHttpClient((string?)null, TimeSpan.FromSeconds(8));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCanvas-Map/1.0");
        return client;
    });

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<LocationResult> GetCurrentLocationAsync(CancellationToken cancellationToken = default)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        var langParam = isZh ? "zh-CN" : "en";

        // 1. Primary: ip-api.com
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var url = $"http://ip-api.com/json/?fields=status,message,country,regionName,city,lat,lon&lang={langParam}";
            using var response = await SharedHttp.Value.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var data = JsonSerializer.Deserialize<IpApiResponse>(json, JsonOptions);
                if (data != null
                    && string.Equals(data.Status, "success", StringComparison.OrdinalIgnoreCase)
                    && data.Lat.HasValue && data.Lon.HasValue)
                {
                    var city = !string.IsNullOrWhiteSpace(data.City) ? data.City : data.RegionName;
                    var fullAddr = $"{data.Country ?? ""} {data.RegionName ?? ""} {data.City ?? ""}".Trim();
                    return new LocationResult(true, data.Lat.Value, data.Lon.Value, city, fullAddr, null);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GeoLocation] Primary ip-api failed: {ex.Message}");
        }

        // 2. Fallback: ipwho.is
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var url = $"https://ipwho.is/?lang={langParam}";
            using var response = await SharedHttp.Value.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var data = JsonSerializer.Deserialize<IpWhoIsResponse>(json, JsonOptions);
                if (data != null
                    && data.Success == true
                    && data.Latitude.HasValue && data.Longitude.HasValue)
                {
                    var city = !string.IsNullOrWhiteSpace(data.City) ? data.City : data.Region;
                    var fullAddr = $"{data.Country ?? ""} {data.Region ?? ""} {data.City ?? ""}".Trim();
                    return new LocationResult(true, data.Latitude.Value, data.Longitude.Value, city, fullAddr, null);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GeoLocation] Fallback ipwho.is failed: {ex.Message}");
        }

        return new LocationResult(
            false, 0, 0, null, null,
            isZh ? "未能获取网络定位，请检查网络连接" : "Unable to get network location, please check your connection");
    }

    private sealed class IpApiResponse
    {
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("regionName")] public string? RegionName { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("lat")] public double? Lat { get; set; }
        [JsonPropertyName("lon")] public double? Lon { get; set; }
    }

    private sealed class IpWhoIsResponse
    {
        [JsonPropertyName("success")] public bool? Success { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("region")] public string? Region { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("latitude")] public double? Latitude { get; set; }
        [JsonPropertyName("longitude")] public double? Longitude { get; set; }
    }
}
