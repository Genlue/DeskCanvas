using System.Runtime.InteropServices;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// cfgmgr32.dll 的薄封装：当 WinRT 容器查询拿不到节点时，直接枚举在位设备节点并用
/// <c>CM_Get_DevNode_Property</c> 读取 PnP 属性（ContainerId / BatteryLevel）。
/// 与 SetupAPI 相比无需句柄管理；所有调用失败都安静返回 false/null。
/// </summary>
internal static class CfgMgr
{
    internal const int CR_SUCCESS = 0;
    private const int CR_BUFFER_SMALL = 0x0000001A;

    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;

    private const uint DEVPROP_TYPE_SBYTE = 0x00000002;
    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_INT16 = 0x00000004;
    private const uint DEVPROP_TYPE_UINT16 = 0x00000005;
    private const uint DEVPROP_TYPE_INT32 = 0x00000006;
    private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    private const uint DEVPROP_TYPE_INT64 = 0x00000008;
    private const uint DEVPROP_TYPE_UINT64 = 0x00000009;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;

    internal static readonly DEVPROPKEY DeviceContainerIdKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    internal static readonly DEVPROPKEY DeviceBatteryLevelKey = new(new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);

    [StructLayout(LayoutKind.Sequential)]
    internal struct DEVPROPKEY
    {
        public Guid FormatId;
        public uint PropertyId;

        public DEVPROPKEY(Guid formatId, uint propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    /// <summary>枚举指定枚举器（BTHENUM / BTHLE / HID ...）下的在位设备实例 Id 列表。</summary>
    public static IReadOnlyList<string> GetDeviceInstanceIds(string enumerator)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(enumerator)) return results;

        try
        {
            const uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var cr = CM_Get_Device_ID_List_SizeW(out var required, enumerator, flags);
                if (cr != CR_SUCCESS || required == 0 || required > 1_000_000) return results;

                var buffer = new char[required + 2];
                cr = CM_Get_Device_ID_ListW(enumerator, buffer, (uint)buffer.Length, flags);
                if (cr == CR_BUFFER_SMALL) continue; // 设备列表在两次调用之间变化，重试一次。
                if (cr != CR_SUCCESS) return results;

                var start = 0;
                for (var i = 0; i < buffer.Length; i++)
                {
                    if (buffer[i] != '\0') continue;
                    if (i > start) results.Add(new string(buffer, start, i - start));
                    start = i + 1;
                }

                return results;
            }
        }
        catch
        {
            // cfgmgr32 不可用（非 Windows / 受限环境）：返回空列表。
        }

        return results;
    }

    public static bool TryLocateDevNode(string instanceId, out uint devInst)
    {
        devInst = 0;
        if (string.IsNullOrWhiteSpace(instanceId)) return false;
        try
        {
            return CM_Locate_DevNodeW(out devInst, instanceId, CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS && devInst != 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetProperty(uint devInst, DEVPROPKEY key, out uint propertyType, out byte[] buffer)
    {
        propertyType = 0;
        buffer = Array.Empty<byte>();
        try
        {
            var localKey = key;
            uint size = 0;
            var cr = CM_Get_DevNode_PropertyW(devInst, ref localKey, out propertyType, null, ref size, 0);
            if (cr != CR_BUFFER_SMALL && cr != CR_SUCCESS) return false;
            if (size == 0 || size > 64 * 1024) return false;

            var data = new byte[size];
            localKey = key;
            cr = CM_Get_DevNode_PropertyW(devInst, ref localKey, out propertyType, data, ref size, 0);
            if (cr != CR_SUCCESS) return false;

            buffer = data;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetGuid(uint devInst, DEVPROPKEY key, out Guid value)
    {
        value = Guid.Empty;
        if (!TryGetProperty(devInst, key, out var type, out var buffer) || buffer.Length == 0) return false;

        if (type == DEVPROP_TYPE_GUID && buffer.Length >= 16)
        {
            value = new Guid(buffer.AsSpan(0, 16));
            return value != Guid.Empty;
        }

        if (type == DEVPROP_TYPE_STRING)
        {
            var text = System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
            return Guid.TryParse(text, out value) && value != Guid.Empty;
        }

        return false;
    }

    public static bool TryGetProblem(uint devInst, out uint problemNumber)
    {
        problemNumber = 0;
        try
        {
            return CM_Get_DevNode_Status(out _, out problemNumber, devInst, 0) == CR_SUCCESS;
        }
        catch
        {
            return false;
        }
    }

    public static int? TryGetBatteryLevel(uint devInst)
    {
        if (!TryGetProperty(devInst, DeviceBatteryLevelKey, out var type, out var buffer)) return null;
        return DecodeBatteryValue(type, buffer);
    }

    internal static int? DecodeBatteryValue(uint type, byte[] buffer)
    {
        if (buffer.Length == 0) return null;

        try
        {
            long value;
            switch (type)
            {
                case DEVPROP_TYPE_SBYTE:
                    value = (sbyte)buffer[0];
                    break;
                case DEVPROP_TYPE_BYTE:
                    value = buffer[0];
                    break;
                case DEVPROP_TYPE_INT16 when buffer.Length >= 2:
                    value = BitConverter.ToInt16(buffer, 0);
                    break;
                case DEVPROP_TYPE_UINT16 when buffer.Length >= 2:
                    value = BitConverter.ToUInt16(buffer, 0);
                    break;
                case DEVPROP_TYPE_INT32 when buffer.Length >= 4:
                    value = BitConverter.ToInt32(buffer, 0);
                    break;
                case DEVPROP_TYPE_UINT32 when buffer.Length >= 4:
                    value = BitConverter.ToUInt32(buffer, 0);
                    break;
                case DEVPROP_TYPE_INT64 when buffer.Length >= 8:
                    value = BitConverter.ToInt64(buffer, 0);
                    break;
                case DEVPROP_TYPE_UINT64 when buffer.Length >= 8:
                    value = BitConverter.ToUInt64(buffer, 0) > long.MaxValue ? -1 : (long)BitConverter.ToUInt64(buffer, 0);
                    break;
                default:
                    if (buffer.Length == 1) value = buffer[0];
                    else return null;
                    break;
            }

            return value is >= 0 and <= 100 ? (int)value : null;
        }
        catch
        {
            return null;
        }
    }
}
