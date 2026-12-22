namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 事件驱动的蓝牙端点监听源抽象。真实实现是 <see cref="WinRtBluetoothEndpointWatcher"/>
/// （同时监听经典蓝牙与 BLE 的 DeviceWatcher），测试可注入假实现。
/// 事件可能来自任意后台线程，订阅方必须线程安全。
/// </summary>
public interface IBluetoothEndpointWatcher : IDisposable
{
    /// <summary>新的 AEP 端点出现（配对设备枚举或新配对）。</summary>
    event EventHandler<BluetoothEndpoint>? EndpointAdded;

    /// <summary>已有端点的属性发生变化（典型场景：System.Devices.Aep.IsConnected 连接/断开）。</summary>
    event EventHandler<BluetoothEndpoint>? EndpointUpdated;

    /// <summary>端点消失（取消配对 / 设备移除），参数为端点 Id。</summary>
    event EventHandler<string>? EndpointRemoved;

    /// <summary>监听器故障（例如无蓝牙硬件、watcher 被系统中止）。</summary>
    event EventHandler<string>? WatcherFaulted;

    /// <summary>至少有一个底层 watcher 正在运行（Running / EnumerationCompleted）。</summary>
    bool IsRunning { get; }

    void Start();

    void Stop();
}
