using System.Globalization;
using DeskCanvas.Runtime;

namespace DeskWidgets.Models;

public enum MetricType
{
    CpuUsage = 0,
    RamUsage = 1,
    DiskUsage = 2,
    NetworkUsage = 3,
    BatteryLevel = 4,
}

public enum DashboardColorMode
{
    LoadThreshold = 0,
    MetricAccent = 1,
}

public sealed class MultiDashboardModel
{
    public MetricType Slot0 { get; set; } = MetricType.CpuUsage;
    public MetricType Slot1 { get; set; } = MetricType.RamUsage;
    public MetricType Slot2 { get; set; } = MetricType.DiskUsage;
    public MetricType Slot3 { get; set; } = MetricType.NetworkUsage;
    public DashboardColorMode ColorMode { get; set; } = DashboardColorMode.LoadThreshold;
    public bool ShowMetricLabelInMedium { get; set; } = false;

    public MetricType GetSlot(int index) => index switch
    {
        0 => Slot0,
        1 => Slot1,
        2 => Slot2,
        3 => Slot3,
        _ => MetricType.CpuUsage,
    };

    public static SystemMetric ToSystemMetric(MetricType type) => type switch
    {
        MetricType.CpuUsage => SystemMetric.CpuUsage,
        MetricType.RamUsage => SystemMetric.RamUsage,
        MetricType.DiskUsage => SystemMetric.DiskUsage,
        MetricType.NetworkUsage => SystemMetric.NetworkUsage,
        MetricType.BatteryLevel => SystemMetric.BatteryLevel,
        _ => SystemMetric.CpuUsage,
    };

    public static string GetDisplayName(MetricType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return type switch
        {
            MetricType.CpuUsage => isZh ? "处理器" : "CPU",
            MetricType.RamUsage => isZh ? "内存" : "Memory",
            MetricType.DiskUsage => isZh ? "磁盘" : "Disk",
            MetricType.NetworkUsage => isZh ? "网络" : "Network",
            MetricType.BatteryLevel => isZh ? "电池" : "Battery",
            _ => "CPU",
        };
    }

    public static string GetShortName(MetricType type) => type switch
    {
        MetricType.CpuUsage => "CPU",
        MetricType.RamUsage => "RAM",
        MetricType.DiskUsage => "Disk",
        MetricType.NetworkUsage => "Net",
        MetricType.BatteryLevel => "Bat",
        _ => "CPU",
    };

    public static double GetPreviewPercent(MetricType type) => type switch
    {
        MetricType.CpuUsage => 34.0,
        MetricType.RamUsage => 68.0,
        MetricType.DiskUsage => 52.0,
        MetricType.NetworkUsage => 21.0,
        MetricType.BatteryLevel => 84.0,
        _ => 42.0,
    };
}
