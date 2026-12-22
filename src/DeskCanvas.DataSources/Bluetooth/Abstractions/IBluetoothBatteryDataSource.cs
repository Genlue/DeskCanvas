namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 蓝牙设备与电量监控数据源。事件驱动（不使用 WMI 轮询），线程安全，可注入测试替身。
/// 所有 WinRT / PnP / GATT 调用都在后台线程执行；事件默认在触发它的后台线程回调，
/// 也可在 <see cref="BluetoothBatteryDataSourceOptions.EventSynchronizationContext"/> 中指定
/// UI 同步上下文（例如 Avalonia 的 UI SynchronizationContext），由数据源负责 Post 到 UI 线程。
/// </summary>
public interface IBluetoothBatteryDataSource : IDisposable
{
    BluetoothDataSourceState State { get; }

    /// <summary>最近一次故障描述（无故障为 null）。</summary>
    string? LastError { get; }

    /// <summary>当前设备快照（不可变列表，按“已连接优先、名称排序”）。</summary>
    IReadOnlyList<BluetoothDeviceInfo> CurrentDevices { get; }

    /// <summary>设备列表变更事件。Version 严格递增，Devices 始终为最新完整快照。</summary>
    event EventHandler<BluetoothDevicesChangedEventArgs>? DevicesChanged;

    /// <summary>运行状态变化事件（Running / Stopped / Faulted）。</summary>
    event EventHandler<BluetoothDataSourceStateChangedEventArgs>? StateChanged;

    /// <summary>诊断日志（电量来源、GATT 失败原因、watcher 故障等），用于排查“为什么没电量”。</summary>
    event EventHandler<string>? DiagnosticLogged;

    void Start();

    Task StopAsync();

    /// <summary>立即对所有已连接设备强制重读一次电量（PnP → GATT 兜底）。</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>最近若干条诊断日志（环形缓冲）。</summary>
    IReadOnlyList<string> GetRecentDiagnostics();
}
