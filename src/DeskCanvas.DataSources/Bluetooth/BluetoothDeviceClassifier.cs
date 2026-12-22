using System.Text.RegularExpressions;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 设备类型分类与名称清理（参考 zonnedev/bluetooth-battery-indicator 的 CoD / BLE Appearance
/// 规则，并合并原 PowerService 的中文/英文名称关键字兜底）。
/// 纯函数，无状态，可直接单元测试。
/// </summary>
public static class BluetoothDeviceClassifier
{
    // Windows 为同一物理设备的音频子节点追加的协议/服务后缀，例如
    // "WH-1000XM4 Hands-Free AG Audio"、"Jabra Evolve2 65 Avrcp Transport"。
    private static readonly Regex ProtocolSuffixRegex = new(
        @"\s+(Hands-Free(\s+AG|\s+HF)?|Avrcp(\s+Transport|\s+传输)?|A2DP\s+SNK|Stereo|Battery\s+Service|Audio)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bluetooth",
        "Bluetooth Device",
        "Bluetooth Peripheral Device",
        "Unknown",
        "Unknown Device",
        "BTHENUM",
        "BTHLE",
        "BTHLEDevice",
        "Battery Service",
    };

    /// <summary>
    /// 去掉 Windows 追加的协议后缀（Hands-Free / Avrcp / Stereo / Audio 等）与
    /// "@oem.inf,%name%;" 资源标签，得到适合展示的设备名。
    /// </summary>
    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var cleaned = name.Replace("\0", string.Empty).Trim();
        if (cleaned.StartsWith('@'))
        {
            var semi = cleaned.IndexOf(';');
            if (semi >= 0 && semi < cleaned.Length - 1)
                cleaned = cleaned[(semi + 1)..].Trim();
        }

        for (var i = 0; i < 4; i++)
        {
            string next;
            try
            {
                next = ProtocolSuffixRegex.Replace(cleaned, string.Empty).Trim();
            }
            catch (RegexMatchTimeoutException)
            {
                break;
            }

            if (next.Length == 0 || next == cleaned) break;
            cleaned = next;
        }

        return string.IsNullOrWhiteSpace(cleaned) ? name.Trim() : cleaned;
    }

    /// <summary>Windows 伪设备/空名称，不作为真实设备展示。</summary>
    public static bool IsGenericName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        return GenericNames.Contains(name.Trim());
    }

    /// <summary>经典蓝牙 Class of Device 主类 / 次类 → 设备类型。</summary>
    public static BluetoothDeviceType ClassifyByCod(int major, int minor)
    {
        switch (major)
        {
            case 4: // Audio/Video
                return minor switch
                {
                    0 or 1 or 2 or 4 or 5 or 6 or 7 or 8 or 10 or 16 => BluetoothDeviceType.Headset,
                    _ => BluetoothDeviceType.Other,
                };

            case 5: // Peripheral (bits 2-7 of CoD = minor class)
                return minor switch
                {
                    1 or 2 => BluetoothDeviceType.Gamepad, // Joystick / Gamepad
                    16 or 48 => BluetoothDeviceType.Keyboard, // Keyboard / Combo keyboard+mouse
                    32 => BluetoothDeviceType.Mouse, // Pointing device
                    _ => BluetoothDeviceType.Other,
                };

            default:
                return BluetoothDeviceType.Other;
        }
    }

    /// <summary>
    /// BLE Appearance（16 位：高 10 位 category、低 6 位 subcategory）→ 设备类型。
    /// 仅 HID（category 15）与 Media Player（category 10）能稳定映射到本模块的类型集合。
    /// </summary>
    public static BluetoothDeviceType ClassifyByAppearance(int appearance)
    {
        if (appearance <= 0) return BluetoothDeviceType.Other;

        var category = (appearance >> 6) & 0x3FF;
        var subcategory = appearance & 0x3F;
        return category switch
        {
            10 => BluetoothDeviceType.Headset, // Generic Media Player / 音频类
            15 => subcategory switch // Generic HID
            {
                1 => BluetoothDeviceType.Keyboard,
                2 => BluetoothDeviceType.Mouse,
                3 or 4 => BluetoothDeviceType.Gamepad, // Joystick / Gamepad
                _ => BluetoothDeviceType.Other,
            },
            _ => BluetoothDeviceType.Other,
        };
    }

    /// <summary>名称关键字兜底（中英文）。</summary>
    public static BluetoothDeviceType InferFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return BluetoothDeviceType.Other;
        var lower = name.ToLowerInvariant();

        // 手柄 / 控制器
        if (ContainsAny(lower, "controller", "gamepad", "game pad", "xbox", "dualsense", "dualshock",
                "joy-con", "joycon", "flydigi", "betop", "8bitdo", "gamesir", "switch pro", "手柄", "摇杆", "八位堂"))
        {
            return BluetoothDeviceType.Gamepad;
        }

        // 耳机 / 音频（必须在 mouse / phone 等之前判断："headphone" 包含 "phone"）
        if (ContainsAny(lower, "headset", "headphone", "earphone", "earbud", "airpod", "buds",
                "soundcore", "qcy", "edifier", "audio", "hands-free", "jabra", "plantronics", "beats",
                "sennheiser", "bose", "freebuds", "wh-1000", "wf-1000", "耳机", "耳麦", "漫步者"))
        {
            return BluetoothDeviceType.Headset;
        }

        // 鼠标
        if (ContainsAny(lower, "mouse", "鼠标", "trackball", "trackpad", "touchpad", "mx master",
                "mx anywhere", "mx ergo", "sc580", "g304", "g502"))
        {
            return BluetoothDeviceType.Mouse;
        }

        // 键盘
        if (ContainsAny(lower, "keyboard", "键盘", "kbd", "keychron", "nuphy", "filco", "ikbc",
                "hhkb", "mx keys"))
        {
            return BluetoothDeviceType.Keyboard;
        }

        return BluetoothDeviceType.Other;
    }

    /// <summary>对单个端点按 CoD → BLE Appearance → 名称兜底 的优先级分类。</summary>
    public static BluetoothDeviceType ClassifyEndpoint(BluetoothEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (endpoint.ClassOfDeviceMajor is int major)
        {
            var byCod = ClassifyByCod(major, endpoint.ClassOfDeviceMinor ?? 0);
            if (byCod != BluetoothDeviceType.Other) return byCod;
        }

        if (endpoint.Appearance is int appearance && endpoint.Appearance > 0)
        {
            var byAppearance = ClassifyByAppearance(appearance);
            if (byAppearance != BluetoothDeviceType.Other) return byAppearance;
        }

        return InferFromName(endpoint.Name);
    }

    /// <summary>
    /// 对同一物理设备（容器）的全部端点分类：置信度 CoD(3) &gt; Appearance(2) &gt; 名称(1)，
    /// 取置信度最高的非 Other 结果；同分时按端点 Id 排序保证确定性。
    /// </summary>
    public static BluetoothDeviceType ClassifyGroup(IEnumerable<BluetoothEndpoint> endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var bestType = BluetoothDeviceType.Other;
        var bestScore = 0;
        foreach (var endpoint in endpoints.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var (type, score) = ClassifyWithConfidence(endpoint);
            if (type != BluetoothDeviceType.Other && score > bestScore)
            {
                bestType = type;
                bestScore = score;
            }
        }

        return bestType;
    }

    private static (BluetoothDeviceType Type, int Score) ClassifyWithConfidence(BluetoothEndpoint endpoint)
    {
        if (endpoint.ClassOfDeviceMajor is int major)
        {
            var byCod = ClassifyByCod(major, endpoint.ClassOfDeviceMinor ?? 0);
            if (byCod != BluetoothDeviceType.Other) return (byCod, 3);
        }

        if (endpoint.Appearance is int appearance and > 0)
        {
            var byAppearance = ClassifyByAppearance(appearance);
            if (byAppearance != BluetoothDeviceType.Other) return (byAppearance, 2);
        }

        var byName = InferFromName(endpoint.Name);
        return byName != BluetoothDeviceType.Other ? (byName, 1) : (BluetoothDeviceType.Other, 0);
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
