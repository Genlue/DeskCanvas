using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 真实 WinRT 实现：同时创建两个 <see cref="DeviceWatcher"/>（AssociationEndpoint 类型）：
/// <list type="bullet">
/// <item>经典蓝牙：<see cref="BluetoothDevice.GetDeviceSelectorFromPairingState"/></item>
/// <item>低功耗蓝牙：<see cref="BluetoothLEDevice.GetDeviceSelectorFromPairingState"/></item>
/// </list>
/// 不使用 WMI 或定时轮询：连接/断开由 <c>System.Devices.Aep.IsConnected</c> 的 Updated 事件驱动。
/// 回调线程上立即把 WinRT 对象转换成纯数据 <see cref="BluetoothEndpoint"/>，不跨线程保留 WinRT 引用。
/// </summary>
public sealed class WinRtBluetoothEndpointWatcher : IBluetoothEndpointWatcher
{
    /// <summary>订阅的属性：真实连接状态、物理设备聚合 Id、类型识别线索。</summary>
    public static readonly IReadOnlyList<string> RequestedProperties =
    [
        BluetoothPropertyParser.IsConnectedKey,      // System.Devices.Aep.IsConnected
        BluetoothPropertyParser.AepContainerIdKey,   // System.Devices.Aep.ContainerId
        BluetoothPropertyParser.DeviceContainerIdKey,// System.Devices.ContainerId（兼容旧投影/设备节点）
        BluetoothPropertyParser.ClassGuidKey,        // System.Devices.ClassGuid
        BluetoothPropertyParser.IsPairedKey,         // System.Devices.Aep.IsPaired
        BluetoothPropertyParser.DeviceAddressKey,    // System.Devices.Aep.DeviceAddress
        BluetoothPropertyParser.CodMajorKey,         // System.Devices.Aep.Bluetooth.Cod.Major
        BluetoothPropertyParser.CodMinorKey,         // System.Devices.Aep.Bluetooth.Cod.Minor
        BluetoothPropertyParser.AppearanceKey,       // System.Devices.Aep.Bluetooth.Le.Appearance
        BluetoothPropertyParser.ProtocolIdKey,       // System.Devices.Aep.ProtocolId
    ];

    // 若系统拒绝扩展属性集，退回最小必需集重试，保证 watcher 仍能创建。
    private static readonly string[] CoreRequestedProperties =
    [
        BluetoothPropertyParser.IsConnectedKey,
        BluetoothPropertyParser.AepContainerIdKey,
        BluetoothPropertyParser.DeviceAddressKey,
        BluetoothPropertyParser.CodMajorKey,
        BluetoothPropertyParser.CodMinorKey,
        BluetoothPropertyParser.AppearanceKey,
    ];

    private readonly object gate = new();
    private Registration? classicRegistration;
    private Registration? bleRegistration;
    private bool classicActive;
    private bool bleActive;
    private bool started;
    private bool disposed;

    public event EventHandler<BluetoothEndpoint>? EndpointAdded;

    public event EventHandler<BluetoothEndpoint>? EndpointUpdated;

    public event EventHandler<string>? EndpointRemoved;

    public event EventHandler<string>? WatcherFaulted;

    public bool IsRunning
    {
        get { lock (gate) return classicActive || bleActive; }
    }

    public bool IsClassicActive
    {
        get { lock (gate) return classicActive; }
    }

    public bool IsBleActive
    {
        get { lock (gate) return bleActive; }
    }

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (started) return;
            started = true;
        }

        // 两个 watcher 都尝试启动后再统一汇报故障：避免 Classic 失败时 BLE 尚未启动，
        // 上层误以为“全部 watcher 都挂了”。
        var errors = new List<string>(2);
        var classicError = StartWatcher(BluetoothTransport.Classic);
        if (classicError is not null) errors.Add(classicError);
        var bleError = StartWatcher(BluetoothTransport.LowEnergy);
        if (bleError is not null) errors.Add(bleError);

        lock (gate)
        {
            // 两个都失败：清空 started，允许调用方稍后重试 Start()。
            if (!classicActive && !bleActive) started = false;
        }

        foreach (var error in errors) RaiseFaulted(error);
    }

    public void Stop()
    {
        Registration? classic;
        Registration? ble;
        lock (gate)
        {
            started = false;
            classic = classicRegistration;
            ble = bleRegistration;
            classicRegistration = null;
            bleRegistration = null;
            classicActive = false;
            bleActive = false;
        }

        StopRegistration(classic);
        StopRegistration(ble);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }

        Stop();
        EndpointAdded = null;
        EndpointUpdated = null;
        EndpointRemoved = null;
        WatcherFaulted = null;
    }

    // ==================== Watcher lifecycle ====================

    private string? StartWatcher(BluetoothTransport transport)
    {
        var registration = new Registration(transport);
        try
        {
            string selector = transport == BluetoothTransport.Classic
                ? BluetoothDevice.GetDeviceSelectorFromPairingState(true)
                : BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);

            var watcher = CreateWatcher(selector);
            registration.Watcher = watcher;
            AttachHandlers(registration);

            lock (gate)
            {
                if (disposed || !started)
                {
                    // Stop()/Dispose() 在启动过程中被调用：不要留下泄漏的 watcher。
                    DetachHandlers(registration);
                    return null;
                }

                if (transport == BluetoothTransport.Classic)
                {
                    classicRegistration = registration;
                    classicActive = true;
                }
                else
                {
                    bleRegistration = registration;
                    bleActive = true;
                }
            }

            watcher.Start();
            return null;
        }
        catch (Exception ex)
        {
            DetachHandlers(registration);
            lock (gate)
            {
                if (transport == BluetoothTransport.Classic)
                {
                    if (ReferenceEquals(classicRegistration, registration)) classicRegistration = null;
                    classicActive = false;
                }
                else
                {
                    if (ReferenceEquals(bleRegistration, registration)) bleRegistration = null;
                    bleActive = false;
                }
            }

            return $"{transport} watcher failed to start: {ex.GetType().Name}: {ex.Message}";
        }
    }

    private static DeviceWatcher CreateWatcher(string selector)
    {
        try
        {
            return DeviceInformation.CreateWatcher(selector, RequestedProperties, DeviceInformationKind.AssociationEndpoint);
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or NotSupportedException)
        {
            return DeviceInformation.CreateWatcher(selector, CoreRequestedProperties, DeviceInformationKind.AssociationEndpoint);
        }
    }

    private void AttachHandlers(Registration registration)
    {
        var watcher = registration.Watcher!;
        var transport = registration.Transport;

        TypedEventHandler<DeviceWatcher, DeviceInformation> added = (_, info) =>
        {
            try
            {
                var endpoint = BluetoothPropertyParser.Parse(info?.Id, info?.Name, info?.Properties, transport);
                if (endpoint is not null) RaiseAdded(endpoint);
            }
            catch
            {
                // 单条畸形数据不能打断 watcher 回调线程。
            }
        };

        TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> updated = (_, update) =>
        {
            try
            {
                if (update is null) return;
                var endpoint = BluetoothPropertyParser.Parse(update.Id, name: null, update.Properties, transport);
                if (endpoint is not null) RaiseUpdated(endpoint);
            }
            catch
            {
            }
        };

        TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> removed = (_, update) =>
        {
            try
            {
                if (update is null || string.IsNullOrWhiteSpace(update.Id)) return;
                RaiseRemoved(update.Id);
            }
            catch
            {
            }
        };

        TypedEventHandler<DeviceWatcher, object> stopped = (sender, _) =>
        {
            try
            {
                var status = sender?.Status ?? DeviceWatcherStatus.Stopped;
                HandleWatcherStopped(transport, status, registration);
            }
            catch
            {
            }
        };

        registration.AddedHandler = added;
        registration.UpdatedHandler = updated;
        registration.RemovedHandler = removed;
        registration.StoppedHandler = stopped;

        watcher.Added += added;
        watcher.Updated += updated;
        watcher.Removed += removed;
        watcher.Stopped += stopped;
    }

    private static void DetachHandlers(Registration registration)
    {
        var watcher = registration.Watcher;
        if (watcher is null) return;

        try
        {
            if (registration.AddedHandler is not null) watcher.Added -= registration.AddedHandler;
            if (registration.UpdatedHandler is not null) watcher.Updated -= registration.UpdatedHandler;
            if (registration.RemovedHandler is not null) watcher.Removed -= registration.RemovedHandler;
            if (registration.StoppedHandler is not null) watcher.Stopped -= registration.StoppedHandler;
        }
        catch
        {
        }
    }

    private void HandleWatcherStopped(BluetoothTransport transport, DeviceWatcherStatus status, Registration registration)
    {
        bool unexpectedAbort;
        lock (gate)
        {
            // 已主动 Stop 的 watcher 不会再回调（Stop 前已解绑事件）；这里只处理系统侧的中止。
            if (transport == BluetoothTransport.Classic)
            {
                if (!ReferenceEquals(classicRegistration, registration)) return;
                classicRegistration = null;
                classicActive = false;
            }
            else
            {
                if (!ReferenceEquals(bleRegistration, registration)) return;
                bleRegistration = null;
                bleActive = false;
            }

            unexpectedAbort = status == DeviceWatcherStatus.Aborted;
        }

        DetachHandlers(registration);
        if (unexpectedAbort)
            RaiseFaulted($"{transport} watcher was aborted by the system (status: {status}).");
    }

    private static void StopRegistration(Registration? registration)
    {
        if (registration is null) return;
        var watcher = registration.Watcher;
        if (watcher is null) return;

        DetachHandlers(registration);
        registration.Watcher = null;

        try
        {
            if (watcher.Status is DeviceWatcherStatus.Started
                or DeviceWatcherStatus.EnumerationCompleted)
            {
                watcher.Stop();
            }
        }
        catch
        {
        }
    }

    // ==================== Event raising ====================

    private void RaiseAdded(BluetoothEndpoint endpoint)
    {
        try { EndpointAdded?.Invoke(this, endpoint); } catch { }
    }

    private void RaiseUpdated(BluetoothEndpoint endpoint)
    {
        try { EndpointUpdated?.Invoke(this, endpoint); } catch { }
    }

    private void RaiseRemoved(string endpointId)
    {
        try { EndpointRemoved?.Invoke(this, endpointId); } catch { }
    }

    private void RaiseFaulted(string message)
    {
        try { WatcherFaulted?.Invoke(this, message); } catch { }
    }

    private sealed class Registration
    {
        public Registration(BluetoothTransport transport) => Transport = transport;

        public BluetoothTransport Transport { get; }

        public DeviceWatcher? Watcher { get; set; }

        public TypedEventHandler<DeviceWatcher, DeviceInformation>? AddedHandler { get; set; }

        public TypedEventHandler<DeviceWatcher, DeviceInformationUpdate>? UpdatedHandler { get; set; }

        public TypedEventHandler<DeviceWatcher, DeviceInformationUpdate>? RemovedHandler { get; set; }

        public TypedEventHandler<DeviceWatcher, object>? StoppedHandler { get; set; }
    }
}
