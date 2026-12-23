using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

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

/// <summary>
/// Host battery discovery (GetSystemPowerStatus) plus device-kind name heuristics used as a
/// fallback when the Bluetooth data source can't classify a device from CoD / Appearance.
/// Bluetooth peripherals come from DeskCanvas.DataSources.Bluetooth.BluetoothBatteryDataSource.
/// Never throws out of the query entry points.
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

    // ==================== Name-based classification fallback ====================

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
}
