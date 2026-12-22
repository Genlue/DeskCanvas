using System.Globalization;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 把 DeviceWatcher 的 requestedProperties 属性包（WinRT IMapView&lt;string, object&gt;）
/// 解析为强类型 <see cref="BluetoothEndpoint"/>。纯函数，便于无硬件测试。
/// </summary>
public static class BluetoothPropertyParser
{
    public const string IsConnectedKey = "System.Devices.Aep.IsConnected";
    public const string AepContainerIdKey = "System.Devices.Aep.ContainerId";
    public const string DeviceContainerIdKey = "System.Devices.ContainerId";
    public const string ClassGuidKey = "System.Devices.ClassGuid";
    public const string IsPairedKey = "System.Devices.Aep.IsPaired";
    public const string DeviceAddressKey = "System.Devices.Aep.DeviceAddress";
    public const string CodMajorKey = "System.Devices.Aep.Bluetooth.Cod.Major";
    public const string CodMinorKey = "System.Devices.Aep.Bluetooth.Cod.Minor";
    public const string AppearanceKey = "System.Devices.Aep.Bluetooth.Le.Appearance";
    public const string ProtocolIdKey = "System.Devices.Aep.ProtocolId";

    private static readonly IReadOnlyDictionary<string, object> Empty = new Dictionary<string, object>();

    /// <summary>
    /// 解析端点。Added 事件传完整属性包与 Name；Updated 事件只传变化的属性包（name 传 null）。
    /// 缺失或类型不符的属性返回 null，由聚合器保留旧值。
    /// </summary>
    public static BluetoothEndpoint? Parse(
        string? id,
        string? name,
        IReadOnlyDictionary<string, object>? properties,
        BluetoothTransport transport)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        properties ??= Empty;
        var containerId = GetGuid(properties, AepContainerIdKey) ?? GetGuid(properties, DeviceContainerIdKey);
        var classGuid = GetGuid(properties, ClassGuidKey)?.ToString("D") ?? GetString(properties, ClassGuidKey);

        return new BluetoothEndpoint
        {
            Id = id.Trim(),
            Name = CleanNameValue(name),
            IsConnected = GetBool(properties, IsConnectedKey),
            ContainerId = containerId,
            Address = GetString(properties, DeviceAddressKey) ?? string.Empty,
            Transport = transport,
            ClassOfDeviceMajor = GetInt(properties, CodMajorKey),
            ClassOfDeviceMinor = GetInt(properties, CodMinorKey),
            Appearance = GetInt(properties, AppearanceKey),
            IsPaired = GetBool(properties, IsPairedKey),
            ClassGuid = classGuid,
        };
    }

    private static string CleanNameValue(string? name)
        => string.IsNullOrWhiteSpace(name) ? string.Empty : name.Replace("\0", string.Empty).Trim();

    private static bool? GetBool(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out var value) || value is null) return null;
        switch (value)
        {
            case bool b:
                return b;
            case string s when bool.TryParse(s, out var parsed):
                return parsed;
            default:
                return null;
        }
    }

    private static int? GetInt(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out var value) || value is null) return null;
        try
        {
            return value switch
            {
                int i => i,
                byte b => b,
                sbyte sb => sb,
                short s => s,
                ushort us => us,
                uint ui when ui <= int.MaxValue => (int)ui,
                long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
                ulong ul when ul <= int.MaxValue => (int)ul,
                string str when int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static Guid? GetGuid(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out var value) || value is null) return null;
        switch (value)
        {
            case Guid guid when guid != Guid.Empty:
                return guid;
            case string s when Guid.TryParse(s, out var parsed) && parsed != Guid.Empty:
                return parsed;
            default:
                return null;
        }
    }

    private static string? GetString(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out var value) || value is null) return null;
        return value is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    }
}
