namespace DeskWidgets.Models;

public sealed class MapModel
{
    public const int MinZoom = 3;
    public const int MaxZoom = 18;

    public double Latitude { get; set; } = 39.9042;
    public double Longitude { get; set; } = 116.4074;
    public int Zoom { get; set; } = 14;
    // "Amap" | "AmapSatellite" | "AppleLight" | "AppleDark" | "OpenStreetMap" | "Google" | "GoogleSatellite" | "GoogleHybrid" | "Baidu"
    public string Provider { get; set; } = "Amap";
    public string BaiduApiKey { get; set; } = "";
    public string LocationName { get; set; } = "北京 · 故宫博物院";
    public string LocationSubtitle { get; set; } = "北京市东城区";
    public bool AutoLocate { get; set; } = false;
    public string? LocatedCity { get; set; }
    public bool ShowPin { get; set; } = true;
    public bool ShowInfoPill { get; set; } = true;
    public bool ShowControls { get; set; } = true;
    public bool ShowScaleBar { get; set; } = true;
    public bool AllowMapDrag { get; set; } = true;
}
