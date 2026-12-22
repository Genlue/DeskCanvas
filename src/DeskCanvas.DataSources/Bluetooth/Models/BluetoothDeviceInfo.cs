namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 逻辑设备类型。分类优先级：经典蓝牙 Class of Device (CoD) → BLE Appearance → 名称关键字兜底。
/// </summary>
public enum BluetoothDeviceType
{
    Other = 0,
    Headset = 1,
    Mouse = 2,
    Keyboard = 3,
    Gamepad = 4,
}

/// <summary>
/// 设备传输通道。单个端点只会是 Classic 或 LowEnergy；同一物理设备的多个端点聚合后
/// 取按位或结果，同时支持经典蓝牙与 BLE 的设备会得到 <see cref="DualMode"/>。
/// </summary>
[Flags]
public enum BluetoothTransport
{
    Unknown = 0,
    Classic = 1,
    LowEnergy = 2,
    DualMode = Classic | LowEnergy,
}

/// <summary>电量读数的来源通道，便于诊断“电量从哪来”。</summary>
public enum BluetoothBatterySource
{
    None = 0,

    /// <summary>PnP 设备属性 DEVPKEY_Device_BatteryLevel（{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2）。</summary>
    Pnp = 1,

    /// <summary>BLE GATT Battery Service 0x180F / Battery Level 0x2A19 一次性读取。</summary>
    GattRead = 2,

    /// <summary>BLE GATT Battery Level 特征值的 Notify 主动推送。</summary>
    GattNotify = 3,
}

/// <summary>
/// 按物理设备（ContainerId）聚合后的统一蓝牙设备数据模型。
/// 该对象不可变，可安全跨线程传递；业务数据只存在数据源层，不进入 Widget。
/// </summary>
public sealed record BluetoothDeviceInfo
{
    /// <summary>物理设备 Id：System.Devices.Aep.ContainerId（缺失时回退为端点 AEP Id）。</summary>
    public required string Id { get; init; }

    /// <summary>清理过协议后缀（Hands-Free / Avrcp / Stereo 等）的展示名称。</summary>
    public required string Name { get; init; }

    public BluetoothDeviceType DeviceType { get; init; }

    /// <summary>容器内任意子节点 IsConnected == true 即为已连接。</summary>
    public bool IsConnected { get; init; }

    /// <summary>0~100；null 表示未知。</summary>
    public int? BatteryLevel { get; init; }

    /// <summary>最近一次设备状态（连接状态 / 电量 / 名称 / 类型等）真正发生变化的时间（UTC）。</summary>
    public DateTimeOffset LastUpdated { get; init; }

    public string Address { get; init; } = string.Empty;

    public BluetoothTransport Transport { get; init; }

    public BluetoothBatterySource BatterySource { get; init; }

    /// <summary>聚合进该物理设备的底层 AEP 端点 Id（如 Stereo / Hands-Free / BLE 子节点）。</summary>
    public IReadOnlyList<string> EndpointIds { get; init; } = [];
}

/// <summary>设备列表变更的种类。Snapshot 用于停止时推送空快照等整体刷新。</summary>
public enum BluetoothDeviceChangeKind
{
    Snapshot = 0,
    Added = 1,
    Updated = 2,
    Removed = 3,
}

/// <summary>数据源状态。</summary>
public enum BluetoothDataSourceState
{
    Created = 0,
    Running = 1,
    Stopped = 2,
    Faulted = 3,
}

/// <summary>一次设备变更事件：始终携带最新完整快照（Devices），Version 严格递增。</summary>
public sealed class BluetoothDevicesChangedEventArgs : EventArgs
{
    public BluetoothDevicesChangedEventArgs(
        long version,
        BluetoothDeviceChangeKind kind,
        string? deviceId,
        BluetoothDeviceInfo? device,
        IReadOnlyList<BluetoothDeviceInfo> devices,
        DateTimeOffset timestamp)
    {
        Version = version;
        Kind = kind;
        DeviceId = deviceId;
        Device = device;
        Devices = devices;
        Timestamp = timestamp;
    }

    public long Version { get; }

    public BluetoothDeviceChangeKind Kind { get; }

    /// <summary>发生变化的设备 Id（Logical Id / ContainerId）。</summary>
    public string? DeviceId { get; }

    /// <summary>变化后的设备；Removed 时为 null。</summary>
    public BluetoothDeviceInfo? Device { get; }

    /// <summary>最新完整设备快照，已按“已连接优先、名称排序”排好序。</summary>
    public IReadOnlyList<BluetoothDeviceInfo> Devices { get; }

    public DateTimeOffset Timestamp { get; }
}

/// <summary>数据源运行状态变化事件参数。</summary>
public sealed class BluetoothDataSourceStateChangedEventArgs : EventArgs
{
    public BluetoothDataSourceStateChangedEventArgs(BluetoothDataSourceState state, string? error, DateTimeOffset timestamp)
    {
        State = state;
        Error = error;
        Timestamp = timestamp;
    }

    public BluetoothDataSourceState State { get; }

    public string? Error { get; }

    public DateTimeOffset Timestamp { get; }
}
