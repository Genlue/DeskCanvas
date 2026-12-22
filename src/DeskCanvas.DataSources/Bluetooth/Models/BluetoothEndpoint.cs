namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 一个底层 AEP（Association Endpoint）端点的原始视图。
/// Added 事件给出完整端点；Updated 事件只填充发生变化的可空字段（Name 为空表示未变化），
/// 由 <see cref="BluetoothDeviceAggregator"/> 按端点 Id 合并。
/// 这是纯数据对象：WinRT 对象不会越过 watcher 边界。
/// </summary>
public sealed record BluetoothEndpoint
{
    /// <summary>AEP 端点 Id（例如 "BluetoothLE#BluetoothLE..." 或 "Bluetooth#Bluetooth..."）。</summary>
    public required string Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public bool? IsConnected { get; init; }

    /// <summary>物理设备聚合 Id（System.Devices.Aep.ContainerId / System.Devices.ContainerId）。</summary>
    public Guid? ContainerId { get; init; }

    public string Address { get; init; } = string.Empty;

    public BluetoothTransport Transport { get; init; }

    /// <summary>经典蓝牙 Class of Device 主类（System.Devices.Aep.Bluetooth.Cod.Major）。</summary>
    public int? ClassOfDeviceMajor { get; init; }

    /// <summary>经典蓝牙 Class of Device 次类（System.Devices.Aep.Bluetooth.Cod.Minor）。</summary>
    public int? ClassOfDeviceMinor { get; init; }

    /// <summary>BLE Appearance（System.Devices.Aep.Bluetooth.Le.Appearance）。</summary>
    public int? Appearance { get; init; }

    public bool? IsPaired { get; init; }

    /// <summary>System.Devices.ClassGuid（可用时作为诊断/分类线索）。</summary>
    public string? ClassGuid { get; init; }
}
