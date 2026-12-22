using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 第二优先级电量通道：BLE GATT 直连 Battery Service (0x180F) 下的 Battery Level 特征值 (0x2A19)。
/// <para>关键防坑：</para>
/// <list type="bullet">
/// <item>只在数据源确认 BLE 端点 <c>IsConnected == true</c> 后才调用 <see cref="BluetoothLEDevice.FromIdAsync"/>；</item>
/// <item>所有 GATT 访问都使用 <see cref="BluetoothCacheMode.Cached"/>，绝不带 Uncached 参数强行读取
/// （设备已断开会阻塞约 7 秒并卡死调用线程）；</item>
/// <item>一次性读取的对象用完立即 Dispose；只有成功订阅 Notify 的会话才持有 WinRT 对象，
/// 并在断开 / 停止 / 降级到 PnP 时立即释放。</item>
/// </list>
/// </summary>
public sealed class BleGattBatteryProbe : IGattBatteryProbe
{
    public static readonly Guid BatteryServiceUuid = new("0000180f-0000-1000-8000-00805f9b34fb");
    public static readonly Guid BatteryLevelCharacteristicUuid = new("00002a19-0000-1000-8000-00805f9b34fb");

    private readonly bool enableNotifications;

    public BleGattBatteryProbe(bool enableNotifications = true)
    {
        this.enableNotifications = enableNotifications;
    }

    public async Task<IGattBatterySession> TryOpenAsync(string bleDeviceId, Action<int> onBatteryLevel, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bleDeviceId))
            return GattBatterySession.Failed("BLE device id is empty.");
        cancellationToken.ThrowIfCancellationRequested();

        BluetoothLEDevice? device = null;
        GattDeviceService? service = null;
        GattCharacteristic? characteristic = null;

        try
        {
            // 数据源已确认 BLE 端点处于连接状态，且 FromIdAsync 只有单参数重载（默认使用缓存信息，
            // 不会像 Uncached 强制发现那样在断开设备上阻塞约 7 秒）。
            device = await BluetoothLEDevice.FromIdAsync(bleDeviceId);
            if (device is null)
                return GattBatterySession.Failed("BluetoothLEDevice.FromIdAsync returned null.");
            if (device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                return Fail("BLE device is not connected.", device, service);

            cancellationToken.ThrowIfCancellationRequested();

            var servicesResult = await device.GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Cached);
            if (servicesResult.Status != GattCommunicationStatus.Success
                || servicesResult.Services is null
                || servicesResult.Services.Count == 0)
            {
                return Fail($"Battery service 0x180F unavailable ({servicesResult.Status}).", device, service);
            }

            service = servicesResult.Services[0];

            var characteristicsResult = await service.GetCharacteristicsForUuidAsync(BatteryLevelCharacteristicUuid, BluetoothCacheMode.Cached);
            if (characteristicsResult.Status != GattCommunicationStatus.Success
                || characteristicsResult.Characteristics is null
                || characteristicsResult.Characteristics.Count == 0)
            {
                return Fail($"Battery level characteristic 0x2A19 unavailable ({characteristicsResult.Status}).", device, service);
            }

            characteristic = characteristicsResult.Characteristics[0];

            int? initialLevel = null;
            var readResult = await characteristic.ReadValueAsync(BluetoothCacheMode.Cached);
            if (readResult.Status == GattCommunicationStatus.Success && readResult.Value is not null)
                initialLevel = ReadBatteryLevel(readResult.Value);

            cancellationToken.ThrowIfCancellationRequested();

            var properties = characteristic.CharacteristicProperties;
            var session = new GattBatterySession(device, service, characteristic, properties, initialLevel, onBatteryLevel);

            // 所有权移交给 session；下面的失败路径由 session 负责释放。
            device = null;
            service = null;
            characteristic = null;

            try
            {
                if (enableNotifications
                    && onBatteryLevel is not null
                    && (properties & GattCharacteristicProperties.Notify) != 0)
                {
                    await session.TryEnableNotificationsAsync(cancellationToken).ConfigureAwait(false);
                }

                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            // GattCharacteristic 不实现 IClosable/IDisposable（由 service 拥有），只需释放 service 与 device。
            WinRtDisposal.DisposeQuietly(service);
            WinRtDisposal.DisposeQuietly(device);
            throw;
        }
        catch (Exception ex)
        {
            WinRtDisposal.DisposeQuietly(service);
            WinRtDisposal.DisposeQuietly(device);
            return GattBatterySession.Failed($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static IGattBatterySession Fail(string message, BluetoothLEDevice? device, GattDeviceService? service)
    {
        WinRtDisposal.DisposeQuietly(service);
        WinRtDisposal.DisposeQuietly(device);
        return GattBatterySession.Failed(message);
    }

    internal static int? ReadBatteryLevel(IBuffer? buffer)
    {
        if (buffer is null) return null;
        try
        {
            using var reader = DataReader.FromBuffer(buffer);
            if (reader.UnconsumedBufferLength < 1) return null;
            var value = reader.ReadByte();
            return value <= 100 ? value : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// 一次 GATT Battery Service 会话：持有 BluetoothLEDevice / GattDeviceService / GattCharacteristic，
/// 在 Dispose 时解绑 ValueChanged 并释放全部 WinRT 对象。实现 <see cref="IGattBatterySession"/>。
/// </summary>
public sealed class GattBatterySession : IGattBatterySession
{
    private readonly BluetoothLEDevice? device;
    private readonly GattDeviceService? service;
    private readonly GattCharacteristic? characteristic;
    private readonly GattCharacteristicProperties properties;
    private readonly Action<int>? onBatteryLevel;
    private int disposed;
    private bool notifySubscribed;

    internal GattBatterySession(
        BluetoothLEDevice? device,
        GattDeviceService? service,
        GattCharacteristic? characteristic,
        GattCharacteristicProperties properties,
        int? initialLevel,
        Action<int>? onBatteryLevel,
        string? error = null)
    {
        this.device = device;
        this.service = service;
        this.characteristic = characteristic;
        this.properties = properties;
        this.onBatteryLevel = onBatteryLevel;
        InitialLevel = initialLevel;
        Error = error;
    }

    public int? InitialLevel { get; }

    public bool NotifySubscribed => notifySubscribed;

    public string? Error { get; }

    internal static GattBatterySession Failed(string error)
        => new(null, null, null, GattCharacteristicProperties.None, null, null, error);

    /// <summary>订阅 Battery Level 的 Notify（先挂事件，再写 CCCD；失败则回滚事件订阅）。</summary>
    internal async Task TryEnableNotificationsAsync(CancellationToken cancellationToken)
    {
        if (characteristic is null || Volatile.Read(ref disposed) != 0) return;
        if ((properties & GattCharacteristicProperties.Notify) == 0) return;

        try
        {
            characteristic.ValueChanged += OnCharacteristicValueChanged;
            var status = await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);

            cancellationToken.ThrowIfCancellationRequested();

            if (status == GattCommunicationStatus.Success)
            {
                notifySubscribed = true;
            }
            else
            {
                UnsubscribeQuietly();
            }
        }
        catch (OperationCanceledException)
        {
            UnsubscribeQuietly();
            throw;
        }
        catch
        {
            UnsubscribeQuietly();
        }
    }

    private void OnCharacteristicValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            var level = BleGattBatteryProbe.ReadBatteryLevel(args.CharacteristicValue);
            if (level is int value && Volatile.Read(ref disposed) == 0)
                onBatteryLevel?.Invoke(value);
        }
        catch
        {
            // 通知回调中的异常不能冒泡到 WinRT 事件线程。
        }
    }

    private void UnsubscribeQuietly()
    {
        try
        {
            if (characteristic is not null) characteristic.ValueChanged -= OnCharacteristicValueChanged;
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        notifySubscribed = false;
        UnsubscribeQuietly();
        // GattCharacteristic 由 GattDeviceService 拥有且不实现 IClosable，解绑事件后随 service 一并释放。
        WinRtDisposal.DisposeQuietly(service);
        WinRtDisposal.DisposeQuietly(device);
    }
}

internal static class WinRtDisposal
{
    public static void DisposeQuietly(IDisposable? resource)
    {
        if (resource is null) return;
        try { resource.Dispose(); } catch { }
    }
}
