namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>一次 GATT Battery Service 会话（已读取初值，可能已订阅 Notify）。</summary>
public interface IGattBatterySession : IDisposable
{
    /// <summary>打开会话时读到的电量初值（0~100）；读取失败为 null。</summary>
    int? InitialLevel { get; }

    /// <summary>是否成功写入 CCCD 并订阅了 Battery Level Notify。</summary>
    bool NotifySubscribed { get; }

    /// <summary>失败原因（成功时为 null），仅用于诊断。</summary>
    string? Error { get; }
}

/// <summary>
/// 第二优先级电量通道：BLE GATT 直连 Battery Service (0x180F) / Battery Level (0x2A19)。
/// 仅在 PnP 读不到电量且已确认 BLE 端点处于连接状态时由数据源调用。
/// </summary>
public interface IGattBatteryProbe
{
    /// <summary>
    /// 打开 GATT 会话：读取一次电量；如特征值支持 Notify 且允许订阅，则保持会话并
    /// 通过 <paramref name="onBatteryLevel"/> 推送后续变化（回调可能来自任意后台线程）。
    /// 不支持 Notify 时调用方读完 <see cref="IGattBatterySession.InitialLevel"/> 后应立即 Dispose。
    /// 失败时返回一个未持有任何原生资源的会话（<see cref="IGattBatterySession.Error"/> 非空），
    /// 只有取消操作会抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<IGattBatterySession> TryOpenAsync(string bleDeviceId, Action<int> onBatteryLevel, CancellationToken cancellationToken);
}
