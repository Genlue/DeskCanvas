using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace DeskWidgets.Services;

public enum DeviceKind
{
    Laptop,
    Headphones,
    Mouse,
    Keyboard,
    Controller,
}

public sealed record BatteryDevice(
    string Name,
    int Percent,
    bool IsCharging,
    DeviceKind Kind);

internal static class PowerService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;

    private const string PropBluetoothBattery = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string PropAepIsConnected = "System.Devices.Aep.IsConnected";
    private const string PropAepCategory = "System.Devices.Aep.Category";

    // Classic Bluetooth & Bluetooth LE Association Endpoint (AEP) protocol IDs
    private const string AepBluetoothSelector =
        "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" " +
        "OR System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\") " +
        "AND System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";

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
    }

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2,
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"),
        pid = 15,
    };

    private static readonly DEVPROPKEY DEVPKEY_NAME = new()
    {
        fmtid = new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"),
        pid = 10,
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14,
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new()
    {
        fmtid = new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"),
        pid = 4,
    };

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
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

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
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

    public static IReadOnlyList<BatteryDevice> QueryLocalOnly()
    {
        var list = new List<BatteryDevice>(1);
        AddLocalMachineBattery(list);
        return list;
    }

    public static IReadOnlyList<BatteryDevice> QueryDevices(bool includePeripherals = true)
    {
        try
        {
            return QueryDevicesAsync(includePeripherals).GetAwaiter().GetResult();
        }
        catch
        {
            return QueryLocalOnly();
        }
    }

    public static async Task<IReadOnlyList<BatteryDevice>> QueryDevicesAsync(bool includePeripherals = true)
    {
        var list = new List<BatteryDevice>(4);
        AddLocalMachineBattery(list);

        if (!includePeripherals || !OperatingSystem.IsWindows())
            return list;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Source 1: WinRT AEP (exact same source Windows 11 Settings uses for Classic HFP + BLE battery)
        try
        {
            await QueryWinRtAepBatteriesAsync(list, seen).ConfigureAwait(false);
        }
        catch { }

        // Source 2: SetupAPI PnP across BTHENUM, BTHLE, BTHLEDEVICE, HID
        if (list.Count < 4)
        {
            try
            {
                QuerySetupApiBluetoothBatteries(list, seen);
            }
            catch { }
        }

        // Source 3: WinRT BLE GATT Battery Service (0x180F / 0x2A19) for BLE devices that don't populate DEVPKEY
        if (list.Count < 4)
        {
            try
            {
                await QueryBleGattBatteriesAsync(list, seen).ConfigureAwait(false);
            }
            catch { }
        }

        return list;
    }

    private static void AddLocalMachineBattery(List<BatteryDevice> list)
    {
        if (OperatingSystem.IsWindows() && GetSystemPowerStatus(out var sps))
        {
            var hasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryLifePercent <= 100;
            if (!hasBattery)
                return;

            var charging = sps.ACLineStatus == 1 || (sps.BatteryFlag & 8) != 0;
            var hostName = Environment.MachineName;
            list.Add(new BatteryDevice(
                string.IsNullOrWhiteSpace(hostName) ? "此电脑" : hostName,
                sps.BatteryLifePercent,
                charging,
                DeviceKind.Laptop));
        }
    }

    private static async Task QueryWinRtAepBatteriesAsync(List<BatteryDevice> list, HashSet<string> seen)
    {
        var props = new[] { PropBluetoothBattery, PropAepIsConnected, PropAepCategory };
        var devices = await DeviceInformation.FindAllAsync(
            AepBluetoothSelector,
            props,
            DeviceInformationKind.AssociationEndpoint).AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);

        foreach (var dev in devices)
        {
            if (list.Count >= 4) break;
            if (!dev.Properties.TryGetValue(PropBluetoothBattery, out var rawBat) || rawBat is null)
                continue;

            int pct;
            try
            {
                pct = Convert.ToInt32(rawBat);
            }
            catch
            {
                continue;
            }

            if (pct < 0 || pct > 100) continue;

            var name = CleanBluetoothName(string.IsNullOrWhiteSpace(dev.Name) ? "蓝牙配件" : dev.Name);
            if (!seen.Add(name)) continue;

            var categoryHint = dev.Properties.TryGetValue(PropAepCategory, out var catObj) && catObj is string[] cats
                ? string.Join(" ", cats)
                : null;
            list.Add(new BatteryDevice(name, pct, false, ClassifyDevice(name, categoryHint)));
        }
    }

    private static void QuerySetupApiBluetoothBatteries(List<BatteryDevice> list, HashSet<string> seen)
    {
        string[] enumerators = ["BTHENUM", "BTHLE", "BTHLEDEVICE", "HID"];
        var batteryBuf = new byte[4];
        var connBuf = new byte[4];
        var nameBuf = new byte[512];

        foreach (var enumerator in enumerators)
        {
            if (list.Count >= 4) break;

            var hDevInfo = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                continue;

            try
            {
                var devInfo = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };

                for (uint i = 0; SetupDiEnumDeviceInfo(hDevInfo, i, ref devInfo); i++)
                {
                    if (list.Count >= 4) break;

                    var batKey = DEVPKEY_Bluetooth_Battery;
                    if (!SetupDiGetDevicePropertyW(hDevInfo, ref devInfo, ref batKey, out _, batteryBuf, (uint)batteryBuf.Length, out var batReq, 0)
                        || batReq == 0)
                    {
                        continue;
                    }

                    // If DEVPKEY_Device_IsConnected is present and explicitly false (0), skip disconnected device.
                    var connKey = DEVPKEY_Device_IsConnected;
                    if (SetupDiGetDevicePropertyW(hDevInfo, ref devInfo, ref connKey, out _, connBuf, (uint)connBuf.Length, out var connReq, 0)
                        && connReq > 0 && connBuf[0] == 0)
                    {
                        continue;
                    }

                    var pct = (int)batteryBuf[0];
                    if (pct < 0 || pct > 100) continue;

                    var devName = ReadBestDeviceName(hDevInfo, ref devInfo, nameBuf);
                    if (!seen.Add(devName)) continue;

                    list.Add(new BatteryDevice(devName, pct, false, ClassifyDevice(devName)));
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }
        }
    }

    private static async Task QueryBleGattBatteriesAsync(List<BatteryDevice> list, HashSet<string> seen)
    {
        var selector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
        var bleInfos = await DeviceInformation.FindAllAsync(selector)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);

        foreach (var info in bleInfos)
        {
            if (list.Count >= 4) break;

            var name = CleanBluetoothName(string.IsNullOrWhiteSpace(info.Name) ? "蓝牙配件" : info.Name);
            if (seen.Contains(name)) continue;

            try
            {
                using var ble = await BluetoothLEDevice.FromIdAsync(info.Id)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (ble is null) continue;

                var svcResult = await ble.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (svcResult.Status != GattCommunicationStatus.Success || svcResult.Services.Count == 0)
                    continue;

                try
                {
                    var service = svcResult.Services[0];
                    var charResult = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached)
                        .AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    if (charResult.Status != GattCommunicationStatus.Success || charResult.Characteristics.Count == 0)
                        continue;

                    var readResult = await charResult.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Cached)
                        .AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    if (readResult.Status != GattCommunicationStatus.Success || readResult.Value is null || readResult.Value.Length == 0)
                        continue;

                    var pct = (int)readResult.Value.ToArray()[0];
                    if (pct < 0 || pct > 100) continue;

                    if (seen.Add(name))
                        list.Add(new BatteryDevice(name, pct, false, ClassifyDevice(name)));
                }
                finally
                {
                    foreach (var svc in svcResult.Services)
                    {
                        try { svc.Dispose(); } catch { }
                    }
                }
            }
            catch
            {
                // Ignore inaccessible GATT devices.
            }
        }
    }

    private static string ReadBestDeviceName(IntPtr hDevInfo, ref SP_DEVINFO_DATA devInfo, byte[] nameBuf)
    {
        DEVPROPKEY[] keys = [DEVPKEY_Device_FriendlyName, DEVPKEY_NAME, DEVPKEY_Device_BusReportedDeviceDesc];
        foreach (var k in keys)
        {
            var key = k;
            if (SetupDiGetDevicePropertyW(hDevInfo, ref devInfo, ref key, out _, nameBuf, (uint)nameBuf.Length, out var req, 0)
                && req >= 2)
            {
                var parsed = System.Text.Encoding.Unicode.GetString(nameBuf, 0, (int)Math.Min(req, nameBuf.Length)).TrimEnd('\0');
                var cleaned = CleanBluetoothName(parsed);
                if (!string.IsNullOrWhiteSpace(cleaned)
                    && !cleaned.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase)
                    && !cleaned.Equals("Battery Service", StringComparison.OrdinalIgnoreCase))
                {
                    return cleaned;
                }
            }
        }
        return "蓝牙配件";
    }

    private static string CleanBluetoothName(string raw)
    {
        string[] suffixes =
        [
            " Hands-Free AG Audio",
            " Hands-Free",
            " Stereo",
            " Avrcp Transport",
            " Battery Service",
            " Audio",
        ];
        foreach (var s in suffixes)
        {
            var idx = raw.IndexOf(s, StringComparison.OrdinalIgnoreCase);
            if (idx > 0) raw = raw[..idx];
        }
        return raw.Trim();
    }

    private static DeviceKind ClassifyDevice(string name, string? aepCategory = null)
    {
        var combined = $"{name} {aepCategory}".ToLowerInvariant();
        if (combined.Contains("mouse") || combined.Contains("鼠标") || combined.Contains("mx master") || combined.Contains("g pro") || combined.Contains("trackpad"))
            return DeviceKind.Mouse;
        if (combined.Contains("keyboard") || combined.Contains("键盘") || combined.Contains("keychron") || combined.Contains("hhkb"))
            return DeviceKind.Keyboard;
        if (combined.Contains("xbox") || combined.Contains("dualsense") || combined.Contains("dualshock") || combined.Contains("controller") || combined.Contains("gamepad") || combined.Contains("手柄"))
            return DeviceKind.Controller;
        return DeviceKind.Headphones;
    }
}
