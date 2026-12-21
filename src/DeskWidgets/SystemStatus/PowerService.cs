using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DeskWidgets.Services;

[JsonConverter(typeof(DeviceKindJsonConverter))]
public enum DeviceKind
{
    Laptop = 0,
    Headphones = 1,
    Mouse = 2,
    Keyboard = 3,
    Controller = 4,
    Phone = 5,
    Other = 6,
}

/// <summary>
/// Tolerant enum converter for DeviceTypeOverrides: accepts both numeric values (0–6) and
/// numeric/name strings so the settings payload shape never breaks model deserialization.
/// </summary>
public sealed class DeviceKindJsonConverter : JsonConverter<DeviceKind>
{
    public override DeviceKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) && Enum.IsDefined(typeof(DeviceKind), number)
                    ? (DeviceKind)number
                    : DeviceKind.Other;

            case JsonTokenType.String:
            {
                var text = reader.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    if (int.TryParse(text, out var parsedNumber) && Enum.IsDefined(typeof(DeviceKind), parsedNumber))
                        return (DeviceKind)parsedNumber;
                    if (Enum.TryParse<DeviceKind>(text, ignoreCase: true, out var named) && Enum.IsDefined(named))
                        return named;
                }
                return DeviceKind.Other;
            }

            case JsonTokenType.Null:
                return DeviceKind.Other;

            default:
                throw new JsonException($"Unexpected token {reader.TokenType} when reading DeviceKind.");
        }
    }

    public override void Write(Utf8JsonWriter writer, DeviceKind value, JsonSerializerOptions options)
        => writer.WriteNumberValue((int)value);
}

public sealed record BatteryDevice(
    string Name,
    int Percent,
    bool IsCharging,
    DeviceKind Kind,
    int RemainingMinutes = -1);

public sealed record PeripheralInfo(
    string Name,
    DeviceKind Kind,
    int Percentage,
    string InstanceId = "",
    bool IsConnected = true);

/// <summary>
/// Battery discovery service. Ported from the v4.14.0 SetupAPI implementation (full-class
/// present-device enumeration reading DEVPKEY_Device_BatteryPercentage, with a registry
/// fallback) because that path actually finds connected Bluetooth peripherals, unlike the
/// WinRT AEP / BLE GATT hybrid it replaces. Never throws out of the query entry points.
/// </summary>
public static class PowerService
{
    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;         // 0: Offline, 1: Online, 255: Unknown
        public byte BatteryFlag;          // 1: High, 2: Low, 4: Critical, 8: Charging, 128: No system battery, 255: Unknown
        public byte BatteryLifePercent;   // 0-100, 255: Unknown
        public byte SystemStatusFlag;
        public int BatteryLifeTime;       // Seconds remaining, -1 if unknown
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const int MaxDevices = 4;

    private static readonly DEVPROPKEY PKEY_Device_BatteryPercentage =
        new(new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);
    private static readonly DEVPROPKEY PKEY_Device_FriendlyName =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly DEVPROPKEY PKEY_NAME =
        new(new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"), 10);
    private static readonly DEVPROPKEY PKEY_Device_DeviceDesc =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    private static readonly DEVPROPKEY PKEY_Device_InstanceId =
        new(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
    private static readonly DEVPROPKEY PKEY_Device_ProblemCode =
        new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 3);
    private static readonly DEVPROPKEY PKEY_DeviceContainer_Category =
        new(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 91);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(
        IntPtr ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    // ==================== Public query contract ====================

    /// <summary>Host battery only — cheap and safe to call from a constructor.</summary>
    public static IReadOnlyList<BatteryDevice> QueryLocalOnly()
    {
        var list = new List<BatteryDevice>(1);
        try
        {
            AddLocalMachineBattery(list);
        }
        catch
        {
            // Never let a P/Invoke failure take the widget down.
        }
        return list;
    }

    public static IReadOnlyList<BatteryDevice> QueryDevices(
        bool includePeripherals = true,
        IReadOnlyDictionary<string, DeviceKind>? overrides = null)
    {
        try
        {
            return QueryDevicesAsync(includePeripherals, overrides).GetAwaiter().GetResult();
        }
        catch
        {
            return QueryLocalOnly();
        }
    }

    public static async Task<IReadOnlyList<BatteryDevice>> QueryDevicesAsync(
        bool includePeripherals = true,
        IReadOnlyDictionary<string, DeviceKind>? overrides = null)
    {
        var list = new List<BatteryDevice>(MaxDevices);
        try
        {
            AddLocalMachineBattery(list);
        }
        catch
        {
            // Keep going with peripherals.
        }

        if (!includePeripherals || !OperatingSystem.IsWindows())
            return list;

        try
        {
            // SetupAPI enumeration walks the whole device tree; keep it off the UI thread.
            var overrideSnapshot = overrides is null
                ? null
                : new Dictionary<string, DeviceKind>(overrides, StringComparer.OrdinalIgnoreCase);
            var peripherals = await Task.Run(() => GetConnectedPeripherals(overrideSnapshot)).ConfigureAwait(false);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in list)
                seen.Add(d.Name);

            foreach (var p in peripherals)
            {
                if (list.Count >= MaxDevices) break;
                if (p.Percentage is < 0 or > 100) continue;
                if (string.IsNullOrWhiteSpace(p.Name)) continue;
                if (!seen.Add(p.Name)) continue;
                list.Add(new BatteryDevice(p.Name, p.Percentage, false, p.Kind, -1));
            }
        }
        catch
        {
            // Keep the local battery snapshot.
        }

        return list;
    }

    private static void AddLocalMachineBattery(List<BatteryDevice> list)
    {
        if (!OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var status))
            return;

        var noBattery = (status.BatteryFlag & 128) != 0;
        var unknownPercent = status.BatteryLifePercent == 255;
        if (noBattery || unknownPercent)
            return;

        var percent = Math.Clamp((int)status.BatteryLifePercent, 0, 100);
        var isCharging = (status.BatteryFlag & 8) != 0
            || (status.ACLineStatus == 1 && percent < 100);
        var remainingMinutes = status.BatteryLifeTime > 0 ? status.BatteryLifeTime / 60 : -1;
        var hostName = Environment.MachineName;

        list.Add(new BatteryDevice(
            string.IsNullOrWhiteSpace(hostName) ? "此电脑" : hostName,
            percent,
            isCharging,
            DeviceKind.Laptop,
            remainingMinutes));
    }

    // ==================== Peripheral discovery (SetupAPI) ====================

    /// <summary>
    /// Enumerates all present device nodes and keeps those that expose a valid
    /// DEVPKEY_Device_BatteryPercentage (Bluetooth/BLE/HID peripherals, etc.).
    /// </summary>
    public static List<PeripheralInfo> GetConnectedPeripherals(IReadOnlyDictionary<string, DeviceKind>? overrides = null)
    {
        var list = new List<PeripheralInfo>();
        if (!OperatingSystem.IsWindows()) return list;

        try
        {
            var hDevInfo = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (hDevInfo != IntPtr.Zero && hDevInfo != new IntPtr(-1))
            {
                try
                {
                    var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    uint index = 0;
                    var found = new Dictionary<string, PeripheralInfo>(StringComparer.OrdinalIgnoreCase);

                    while (SetupDiEnumDeviceInfo(hDevInfo, index++, ref devData))
                    {
                        try
                        {
                            if (!TryGetProperty(hDevInfo, ref devData, PKEY_Device_BatteryPercentage, out var propType, out var buffer)
                                || buffer is null || buffer.Length == 0)
                            {
                                continue;
                            }

                            int battery;
                            if (propType is 17 or 3) // DEVPROP_TYPE_BYTE / SBYTE
                                battery = buffer[0];
                            else if (propType == 7 && buffer.Length >= 4) // DEVPROP_TYPE_UINT32
                                battery = BitConverter.ToInt32(buffer, 0);
                            else
                                battery = buffer[0];

                            if (battery is < 0 or > 100) continue;

                            var problemCode = GetUInt32Property(hDevInfo, ref devData, PKEY_Device_ProblemCode);
                            if (problemCode != 0) continue;

                            var rawName = GetStringProperty(hDevInfo, ref devData, PKEY_Device_FriendlyName)
                                ?? GetStringProperty(hDevInfo, ref devData, PKEY_NAME)
                                ?? GetStringProperty(hDevInfo, ref devData, PKEY_Device_DeviceDesc)
                                ?? "Unknown Device";

                            var cleanName = CleanDeviceName(rawName);
                            if (string.IsNullOrWhiteSpace(cleanName)) continue;

                            // Skip Windows pseudo entries that only expose a generic battery class.
                            if (cleanName.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase)
                                || cleanName.Equals("Battery Service", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var instanceId = GetStringProperty(hDevInfo, ref devData, PKEY_Device_InstanceId) ?? string.Empty;
                            var category = GetStringProperty(hDevInfo, ref devData, PKEY_DeviceContainer_Category);
                            var kind = ResolveDeviceKind(cleanName, rawName, category, overrides);

                            // Multiple protocol nodes (A2DP / HFP / Avrcp) collapse into one entry;
                            // keep the highest reported battery percentage.
                            if (!found.TryGetValue(cleanName, out var existing) || battery > existing.Percentage)
                                found[cleanName] = new PeripheralInfo(cleanName, kind, battery, instanceId, true);
                        }
                        catch
                        {
                            // Skip malformed device nodes.
                        }
                    }

                    list.AddRange(found.Values);
                    list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(hDevInfo);
                }
            }

            // Fallback for devices that only expose battery keys in the registry.
            if (list.Count == 0)
                list.AddRange(GetPeripheralsFromRegistry(overrides));
        }
        catch
        {
            // Never throw out of discovery.
        }

        return list;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static List<PeripheralInfo> GetPeripheralsFromRegistry(IReadOnlyDictionary<string, DeviceKind>? overrides)
    {
        var list = new List<PeripheralInfo>();
        string[] rootPaths =
        [
            @"SYSTEM\CurrentControlSet\Enum\BTHLEDevice",
            @"SYSTEM\CurrentControlSet\Enum\BTHLE",
            @"SYSTEM\CurrentControlSet\Enum\BTHENUM",
            @"SYSTEM\CurrentControlSet\Enum\HID",
        ];

        foreach (var rootPath in rootPaths)
        {
            try
            {
                using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(rootPath);
                if (root == null) continue;

                foreach (var subKeyName in root.GetSubKeyNames())
                {
                    using var subKey = root.OpenSubKey(subKeyName);
                    if (subKey == null) continue;

                    foreach (var instanceName in subKey.GetSubKeyNames())
                    {
                        using var instanceKey = subKey.OpenSubKey(instanceName);
                        if (instanceKey == null) continue;

                        using var devParams = instanceKey.OpenSubKey("Device Parameters");
                        if (devParams == null) continue;

                        var batteryObj = devParams.GetValue("BatteryPercentage") ?? devParams.GetValue("BatteryLifePercent");
                        if (batteryObj is not (int or byte or short or long)) continue;

                        int percent;
                        try { percent = Convert.ToInt32(batteryObj); }
                        catch { continue; }
                        if (percent is < 0 or > 100) continue;

                        var rawName = instanceKey.GetValue("FriendlyName") as string
                            ?? instanceKey.GetValue("DeviceDesc") as string
                            ?? subKeyName;

                        var clean = CleanDeviceName(rawName);
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        var kind = ResolveDeviceKind(clean, rawName, null, overrides);
                        list.Add(new PeripheralInfo(clean, kind, percent, $"{rootPath}\\{subKeyName}\\{instanceName}"));
                    }
                }
            }
            catch
            {
                // Skip unreadable registry roots.
            }
        }

        return list;
    }

    // ==================== Name cleaning & classification ====================

    private static readonly Regex SuffixRegex = new(
        @"\s+(Hands-Free(\s+AG|\s+HF)?|Avrcp(\s+Transport|\s+传输)?|A2DP\s+SNK|Stereo|Battery\s+Service|Audio)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Strips Windows protocol suffixes (Hands-Free, Avrcp, Stereo, etc.) and registry resource tags.
    /// </summary>
    public static string CleanDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var cleaned = name.Trim();
        if (cleaned.StartsWith('@'))
        {
            var semi = cleaned.IndexOf(';');
            if (semi >= 0 && semi < cleaned.Length - 1)
                cleaned = cleaned[(semi + 1)..].Trim();
        }

        // Strip trailing protocol/service suffixes repeatedly (e.g. "Foo Stereo Audio").
        for (var i = 0; i < 4; i++)
        {
            var next = SuffixRegex.Replace(cleaned, string.Empty).Trim();
            if (next.Length == 0 || next == cleaned) break;
            cleaned = next;
        }

        return string.IsNullOrEmpty(cleaned) ? name.Trim() : cleaned;
    }

    public static DeviceKind ResolveDeviceKind(
        string cleanName,
        string rawName,
        string? category = null,
        IReadOnlyDictionary<string, DeviceKind>? overrides = null)
    {
        if (overrides != null)
        {
            if (overrides.TryGetValue(cleanName, out var k1)) return k1;
            if (overrides.TryGetValue(rawName, out var k2)) return k2;
            var trimmed = cleanName.Trim();
            if (trimmed.Length > 0 && overrides.TryGetValue(trimmed, out var k3)) return k3;
        }

        return InferDeviceKind(cleanName, category);
    }

    public static DeviceKind InferDeviceKind(string name, string? category = null)
    {
        if (!string.IsNullOrEmpty(category)
            && (category.Contains("Gamepad", StringComparison.OrdinalIgnoreCase)
                || category.Contains("Controller", StringComparison.OrdinalIgnoreCase)))
        {
            return DeviceKind.Controller;
        }

        var lower = name.ToLowerInvariant();

        // Controllers / gamepads
        if (lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("xbox") ||
            lower.Contains("dualsense") || lower.Contains("dualshock") || lower.Contains("joy-con") ||
            lower.Contains("joycon") || lower.Contains("flydigi") || lower.Contains("betop") ||
            lower.Contains("8bitdo") || lower.Contains("gamesir") || lower.Contains("switch") ||
            lower.Contains("手柄") || lower.Contains("摇杆") || lower.Contains("八位堂"))
        {
            return DeviceKind.Controller;
        }

        // Headphones / earphones (checked before "phone" — "headphone" contains "phone")
        if (lower.Contains("headset") || lower.Contains("headphone") || lower.Contains("earphone") ||
            lower.Contains("earbud") || lower.Contains("airpod") || lower.Contains("buds") ||
            lower.Contains("soundcore") || lower.Contains("qcy") || lower.Contains("edifier") ||
            lower.Contains("audio") || lower.Contains("hands-free") || lower.Contains("耳机") ||
            lower.Contains("耳麦") || lower.Contains("漫步者"))
        {
            return DeviceKind.Headphones;
        }

        // Mice
        if (lower.Contains("mouse") || lower.Contains("鼠标") || lower.Contains("trackball") ||
            lower.Contains("trackpad") || lower.Contains("touchpad") || lower.Contains("mx master") ||
            lower.Contains("sc580") || lower.Contains("g304") || lower.Contains("g502"))
        {
            return DeviceKind.Mouse;
        }

        // Keyboards
        if (lower.Contains("keyboard") || lower.Contains("键盘") || lower.Contains("kbd") ||
            lower.Contains("keychron") || lower.Contains("nuphy") || lower.Contains("filco") ||
            lower.Contains("ikbc") || lower.Contains("hhkb"))
        {
            return DeviceKind.Keyboard;
        }

        // Phones
        if (lower.Contains("iphone") || lower.Contains("phone") || lower.Contains("手机") ||
            lower.Contains("redmi") || lower.Contains("xiaomi") || lower.Contains("huawei") ||
            lower.Contains("honor") || lower.Contains("galaxy") || lower.Contains("oneplus") ||
            lower.Contains("oppo") || lower.Contains("vivo") || lower.Contains("pixel") ||
            lower.Contains("小米") || lower.Contains("华为") || lower.Contains("荣耀"))
        {
            return DeviceKind.Phone;
        }

        return DeviceKind.Other;
    }

    // ==================== SetupAPI property helpers ====================

    private static bool TryGetProperty(
        IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, DEVPROPKEY key, out uint propertyType, out byte[]? buffer)
    {
        propertyType = 0;
        buffer = null;

        var localKey = key;
        if (!SetupDiGetDevicePropertyW(hDevInfo, ref devData, ref localKey, out _, null, 0, out var requiredSize, 0)
            && requiredSize == 0)
        {
            return false;
        }

        if (requiredSize == 0 || requiredSize > 64 * 1024)
            return false;

        var buf = new byte[requiredSize];
        if (!SetupDiGetDevicePropertyW(hDevInfo, ref devData, ref localKey, out propertyType, buf, requiredSize, out _, 0))
            return false;

        buffer = buf;
        return true;
    }

    private static string? GetStringProperty(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, DEVPROPKEY key)
    {
        if (!TryGetProperty(hDevInfo, ref devData, key, out var type, out var buffer) || buffer is null)
            return null;

        if (type != 18) // DEVPROP_TYPE_STRING
            return null;

        var value = Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static uint GetUInt32Property(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, DEVPROPKEY key)
    {
        if (!TryGetProperty(hDevInfo, ref devData, key, out var type, out var buffer) || buffer is null)
            return 0;

        return type == 7 && buffer.Length >= 4 ? BitConverter.ToUInt32(buffer, 0) : 0;
    }
}
