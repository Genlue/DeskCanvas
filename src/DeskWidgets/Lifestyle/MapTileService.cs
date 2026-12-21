using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using DeskCanvas.Core;
using DeskCanvas.Core.Services;
using DeskWidgets.Models;

namespace DeskWidgets.Services;

internal sealed class MapTileService : IDisposable
{
    public const double TileSize = 256.0;
    private const double EarthRadiusMeters = 6378137.0;
    private const double MinLatitude = -85.05112878;
    private const double MaxLatitude = 85.05112878;
    private const long MaxMemoryCacheBytes = 40L * 1024 * 1024;

    private static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var client = ProxySettings.CreateHttpClient((string?)null, TimeSpan.FromSeconds(8));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCanvas-Map/1.0");
        return client;
    });

    private readonly ConcurrentDictionary<string, Bitmap> memoryCache = new();
    private readonly ConcurrentDictionary<string, byte> inFlight = new();
    private readonly ConcurrentQueue<string> fifoKeys = new();
    private readonly string diskCacheRoot;
    private long memoryBytes;
    private bool disposed;

    public event Action? TileLoaded;

    public MapTileService()
    {
        diskCacheRoot = Path.Combine(Const.CacheFolder, "Map");
        try { Directory.CreateDirectory(diskCacheRoot); } catch { }
    }

    public static (double WorldX, double WorldY) LatLonToWorldPixels(double lat, double lon, int zoom)
    {
        var clampedLat = Math.Clamp(lat, MinLatitude, MaxLatitude);
        var wrappedLon = ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        var mapSize = TileSize * (1 << zoom);
        var x = (wrappedLon + 180.0) / 360.0 * mapSize;
        var sinLat = Math.Sin(clampedLat * Math.PI / 180.0);
        var y = (0.5 - Math.Log((1.0 + sinLat) / (1.0 - sinLat)) / (4.0 * Math.PI)) * mapSize;
        return (x, y);
    }

    public static (double Lat, double Lon) WorldPixelsToLatLon(double worldX, double worldY, int zoom)
    {
        var mapSize = TileSize * (1 << zoom);
        var x = (worldX / mapSize) - 0.5;
        var y = 0.5 - (Math.Clamp(worldY, 0.0, mapSize) / mapSize);
        var lon = 360.0 * x;
        var lat = 90.0 - 360.0 * Math.Atan(Math.Exp(-y * 2.0 * Math.PI)) / Math.PI;
        return (Math.Clamp(lat, MinLatitude, MaxLatitude), ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0);
    }

    public static (double Lat, double Lon) Wgs84ToGcj02(double lat, double lon)
    {
        if (IsOutOfChina(lat, lon))
            return (lat, lon);

        var (dLat, dLon) = DeltaGcj02(lat, lon);
        return (lat + dLat, lon + dLon);
    }

    public static (double Lat, double Lon) Gcj02ToWgs84(double lat, double lon)
    {
        if (IsOutOfChina(lat, lon))
            return (lat, lon);

        var (dLat, dLon) = DeltaGcj02(lat, lon);
        return (lat - dLat, lon - dLon);
    }

    public static bool UsesGcj02(string? provider) => NormalizeProvider(provider) is "Amap" or "AmapSatellite";

    private static bool IsOutOfChina(double lat, double lon) =>
        lon < 72.004 || lon > 137.8347 || lat < 0.8293 || lat > 55.8271;

    private static (double dLat, double dLon) DeltaGcj02(double lat, double lon)
    {
        const double a = 6378245.0;
        const double ee = 0.00669342162296594323;
        var x = lon - 105.0;
        var y = lat - 35.0;

        var dLat = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
        dLat += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        dLat += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
        dLat += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320.0 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;

        var dLon = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
        dLon += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        dLon += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
        dLon += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;

        var radLat = lat / 180.0 * Math.PI;
        var magic = Math.Sin(radLat);
        magic = 1.0 - ee * magic * magic;
        var sqrtMagic = Math.Sqrt(magic);
        dLat = (dLat * 180.0) / ((a * (1.0 - ee)) / (magic * sqrtMagic) * Math.PI);
        dLon = (dLon * 180.0) / (a / sqrtMagic * Math.Cos(radLat) * Math.PI);
        return (dLat, dLon);
    }

    public static double MetersPerPixel(double lat, int zoom)
    {
        var clampedLat = Math.Clamp(lat, MinLatitude, MaxLatitude);
        return Math.Cos(clampedLat * Math.PI / 180.0) * 2.0 * Math.PI * EarthRadiusMeters / (TileSize * (1 << zoom));
    }

    public Bitmap? TryGetTile(string provider, int z, int x, int y, CancellationToken ct, string? baiduApiKey = null)
    {
        if (disposed || z < MapModel.MinZoom || z > MapModel.MaxZoom)
            return null;

        var maxTile = 1 << z;
        if (y < 0 || y >= maxTile)
            return null;

        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var normProvider = NormalizeProvider(provider);
        var apiKey = normProvider == "Baidu" ? baiduApiKey?.Trim() ?? string.Empty : string.Empty;
        // The Baidu static-image endpoint is keyed by AK, so the cache key must change with it.
        var keySuffix = apiKey.Length > 0 ? $"_{ShortHash(apiKey)}" : string.Empty;
        var key = $"{normProvider}{keySuffix}_{z}_{wrappedX}_{y}";

        if (memoryCache.TryGetValue(key, out var cached))
            return cached;

        if (inFlight.TryAdd(key, 0))
            _ = FetchTileAsync(normProvider, z, wrappedX, y, key, apiKey, ct);

        return null;
    }

    private static string ShortHash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    private async Task FetchTileAsync(string provider, int z, int x, int y, string key, string apiKey, CancellationToken ct)
    {
        try
        {
            var cacheFolder = provider switch
            {
                "AppleLight" or "AppleDark" => $"{provider}_arcgis",
                "Baidu" when apiKey.Length > 0 => $"Baidu_{ShortHash(apiKey)}",
                _ => provider,
            };
            var diskPath = Path.Combine(diskCacheRoot, cacheFolder, z.ToString(), $"{x}_{y}.tile");
            byte[]? bytes = null;

            if (File.Exists(diskPath))
            {
                try { bytes = await File.ReadAllBytesAsync(diskPath, ct).ConfigureAwait(false); }
                catch { bytes = null; }
            }

            if (bytes == null || bytes.Length < 100)
            {
                var url = GetTileUrl(provider, z, x, y, apiKey);
                if (string.IsNullOrEmpty(url)) return;

                using var resp = await SharedHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;

                bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes.Length < 100) return;

                try
                {
                    var dir = Path.GetDirectoryName(diskPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    await File.WriteAllBytesAsync(diskPath, bytes, ct).ConfigureAwait(false);
                }
                catch { }
            }

            if (disposed || ct.IsCancellationRequested) return;

            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new Bitmap(ms);
            var estBytes = (long)bmp.PixelSize.Width * bmp.PixelSize.Height * 4L;

            if (memoryCache.TryAdd(key, bmp))
            {
                if (Volatile.Read(ref disposed))
                {
                    if (memoryCache.TryRemove(key, out var removed))
                        PostDisposeBitmap(removed);
                    return;
                }
                fifoKeys.Enqueue(key);
                Interlocked.Add(ref memoryBytes, estBytes);
                TrimMemoryCache();
                TileLoaded?.Invoke();
            }
            else
            {
                bmp.Dispose();
            }
        }
        catch { }
        finally
        {
            inFlight.TryRemove(key, out _);
        }
    }

    private static void PostDisposeBitmap(Bitmap bmp)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try { bmp.Dispose(); } catch { }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void TrimMemoryCache()
    {
        while (Interlocked.Read(ref memoryBytes) > MaxMemoryCacheBytes && fifoKeys.TryDequeue(out var oldKey))
        {
            if (memoryCache.TryRemove(oldKey, out var oldBmp))
            {
                var est = (long)oldBmp.PixelSize.Width * oldBmp.PixelSize.Height * 4L;
                Interlocked.Add(ref memoryBytes, -est);
                PostDisposeBitmap(oldBmp);
            }
        }
    }

    public static string NormalizeProvider(string? provider) => provider?.Trim() switch
    {
        "AppleLight" => "AppleLight",
        "AppleDark" => "AppleDark",
        "AmapSatellite" => "AmapSatellite",
        "OpenStreetMap" => "OpenStreetMap",
        "Google" => "Google",
        "GoogleSatellite" => "GoogleSatellite",
        "GoogleHybrid" => "GoogleHybrid",
        "Baidu" => "Baidu",
        _ => "Amap",
    };

    private static string GetTileUrl(string provider, int z, int x, int y, string? baiduApiKey)
    {
        var subInt = (int)(Math.Abs((long)x + y) % 4);

        return provider switch
        {
            "AmapSatellite" =>
                $"https://webst0{subInt + 1}.is.autonavi.com/appmaptile?style=6&x={x}&y={y}&z={z}",
            "Google" =>
                $"https://mt{subInt}.google.com/vt/lyrs=m&hl=zh-CN&x={x}&y={y}&z={z}",
            "GoogleSatellite" =>
                $"https://mt{subInt}.google.com/vt/lyrs=s&hl=zh-CN&x={x}&y={y}&z={z}",
            "GoogleHybrid" =>
                $"https://mt{subInt}.google.com/vt/lyrs=y&hl=zh-CN&x={x}&y={y}&z={z}",
            "AppleLight" =>
                $"https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Light_Gray_Base/MapServer/tile/{z}/{y}/{x}",
            "AppleDark" =>
                $"https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}",
            "OpenStreetMap" =>
                $"https://tile.openstreetmap.org/{z}/{x}/{y}.png",
            // Baidu static-image tiles need an AK; an empty AK falls back to the Amap standard tile.
            "Baidu" when !string.IsNullOrWhiteSpace(baiduApiKey) =>
                $"https://api.map.baidu.com/staticimage/v2?ak={Uri.EscapeDataString(baiduApiKey.Trim())}&center={x},{y}&width=256&height=256&zoom={z}",
            _ =>
                $"https://webrd0{subInt + 1}.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}",
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var kv in memoryCache)
        {
            try { kv.Value.Dispose(); } catch { }
        }
        memoryCache.Clear();
    }
}
