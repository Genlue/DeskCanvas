namespace DeskCanvas.DataSources.Bluetooth;

/// <summary><see cref="BluetoothBatteryDataSource"/> 的可选配置。</summary>
public sealed class BluetoothBatteryDataSourceOptions
{
    /// <summary>
    /// 已连接设备的周期性电量兜底刷新间隔（PnP 属性变化并不总会触发 watcher 事件，
    /// 因此保留一个低频后台刷新）。设为 <see cref="TimeSpan.Zero"/> 可关闭；默认 60 秒。
    /// 连接/断开状态本身完全由 DeviceWatcher 事件驱动，与此定时器无关。
    /// </summary>
    public TimeSpan BatteryRefreshInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// GATT 失败（设备没有 Battery Service 等）后的重试冷却时间，避免反复打开 GATT 连接。
    /// 手动 <see cref="IBluetoothBatteryDataSource.RefreshAsync"/> 或重新连接会绕过冷却。
    /// </summary>
    public TimeSpan GattRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>PnP 属性读不到电量且 BLE 端点已连接时，是否允许 GATT 兜底。默认开启。</summary>
    public bool EnableGattFallback { get; init; } = true;

    /// <summary>GATT 兜底时，若 Battery Level 特征值支持 Notify，是否订阅主动推送。默认开启。</summary>
    public bool EnableGattNotifications { get; init; } = true;

    /// <summary>
    /// 设备断开后是否保留最后一次电量读数（默认保留，避免重新连接前 UI 闪成“未知”）。
    /// 设为 false 时断开即清空电量。
    /// </summary>
    public bool KeepLastBatteryOnDisconnect { get; init; } = true;

    /// <summary>
    /// 可选的事件同步上下文。设置后所有 DevicesChanged / StateChanged 事件都会通过
    /// <see cref="SynchronizationContext.Post"/> 投递到该上下文（例如 UI 线程），
    /// 并保证按 Version 顺序到达；为 null 时事件在触发它的后台线程上回调。
    /// </summary>
    public SynchronizationContext? EventSynchronizationContext { get; init; }

    /// <summary>时间源（测试可注入 FakeTimeProvider）。</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    internal void Validate()
    {
        if (BatteryRefreshInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(BatteryRefreshInterval), "BatteryRefreshInterval must not be negative.");
        if (GattRetryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(GattRetryDelay), "GattRetryDelay must not be negative.");
        if (TimeProvider is null)
            throw new ArgumentNullException(nameof(TimeProvider));
    }
}
