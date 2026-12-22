namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 第一优先级电量通道：读取 PnP 设备属性 DEVPKEY_Device_BatteryLevel。
/// 真实实现 <see cref="PnpBatteryProbe"/> 先走 WinRT 容器查询，失败时退回 cfgmgr32。
/// 不得抛出异常：读不到时返回 null（实现内部已捕获并降级）。
/// </summary>
public interface IPnpBatteryProbe
{
    /// <param name="deviceId">逻辑设备 Id（ContainerId 的 "D" 格式字符串）。</param>
    /// <returns>0~100 的电量；读不到返回 null。</returns>
    Task<int?> TryReadAsync(string deviceId, CancellationToken cancellationToken = default);
}
