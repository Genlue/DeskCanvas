using System.Globalization;
using Windows.Devices.Enumeration;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 第一优先级电量通道：PnP 设备属性 DEVPKEY_Device_BatteryLevel
/// （Property Key = <c>{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2</c>，DEVPROP_TYPE_BYTE，0~100）。
/// <para>
/// 读取策略：
/// 1. 首选 WinRT：<c>DeviceInformation.FindAllAsync("System.Devices.ContainerId:=\"{guid}\"", [key], Device)</c>，
///    一次性拿到该物理设备容器下所有节点（音频节点、HID 节点等）的电量属性；
/// 2. WinRT 抛错或完全没有返回节点时，退回 cfgmgr32（<c>CM_Get_DevNode_Property</c>）枚举
///    BTHENUM / BTHLE / BTHLEDevice / HID 在位节点，按 ContainerId 匹配后读取同一属性。
/// </para>
/// 全部工作在后台线程执行，任何异常都被吞掉并降级为 null，绝不阻塞 UI 或让上层崩溃。
/// </summary>
public sealed class PnpBatteryProbe : IPnpBatteryProbe
{
    /// <summary>DEVPKEY_Device_BatteryLevel = {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2。</summary>
    public const string BatteryLevelPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    private static readonly string[] BatteryPropertyKeys = [BatteryLevelPropertyKey];

    // 常见携带蓝牙外设电量属性的枚举器；HID 节点可能与蓝牙设备共享同一 ContainerId。
    private static readonly string[] NativeEnumerators = ["BTHENUM", "BTHLE", "BTHLEDevice", "HID"];

    public Task<int?> TryReadAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return Task.FromResult<int?>(null);

        // 确保即使调用方来自 UI 线程，WinRT 异步与属性查询也全部发生在后台线程。
        return Task.Run(() => TryReadCoreAsync(deviceId, cancellationToken), cancellationToken);
    }

    private static async Task<int?> TryReadCoreAsync(string deviceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParse(deviceId, out var containerId) || containerId == Guid.Empty)
            return null;

        // ---------- 通道 1：WinRT 容器查询 ----------
        try
        {
            var (queried, level) = await TryReadWithWinRtAsync(containerId, ct).ConfigureAwait(false);
            if (level is int found) return found;

            // WinRT 已经看到了节点但都没暴露电量属性 → 属性存储本身没有该值，cfgmgr 结果也一样。
            if (queried) return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // WinRT 查询失败（COM 错误 / 服务不可用）→ 走 cfgmgr32 兜底。
        }

        ct.ThrowIfCancellationRequested();

        // ---------- 通道 2：cfgmgr32 CM_Get_DevNode_Property ----------
        return TryReadWithCfgMgr(containerId);
    }

    private static async Task<(bool Queried, int? Level)> TryReadWithWinRtAsync(Guid containerId, CancellationToken ct)
    {
        var aqs = $"System.Devices.ContainerId:=\"{containerId:B}\"";
        var nodes = await DeviceInformation
            .FindAllAsync(aqs, BatteryPropertyKeys, DeviceInformationKind.Device)
            .AsTask(ct)
            .ConfigureAwait(false);

        if (nodes is null || nodes.Count == 0) return (false, null);

        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (node.Properties is null) continue;
                if (!node.Properties.TryGetValue(BatteryLevelPropertyKey, out var raw)) continue;
                var level = ExtractBatteryLevel(raw);
                if (level is not null) return (true, level);
            }
            catch
            {
                // 单个节点属性读取失败，继续尝试容器内其他节点。
            }
        }

        return (true, null);
    }

    /// <summary>把 PnP 属性值（byte / ushort / uint / int / string 等）规范成 0~100 的电量；无效返回 null。</summary>
    public static int? ExtractBatteryLevel(object? value)
    {
        if (value is null) return null;

        try
        {
            long level;
            switch (value)
            {
                case byte b: level = b; break;
                case sbyte sb: level = sb; break;
                case short s: level = s; break;
                case ushort us: level = us; break;
                case int i: level = i; break;
                case uint ui: level = ui; break;
                case long l: level = l; break;
                case ulong ul when ul <= long.MaxValue: level = (long)ul; break;
                case string text when int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                    level = parsed;
                    break;
                default:
                    return null;
            }

            return level is >= 0 and <= 100 ? (int)level : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// cfgmgr32 兜底：枚举蓝牙/HID 在位节点，按 DEVPKEY_Device_ContainerId 匹配后读取
    /// DEVPKEY_Device_BatteryLevel；跳过存在问题的节点（ProblemCode != 0）。
    /// </summary>
    public static int? TryReadWithCfgMgr(Guid containerId)
    {
        if (containerId == Guid.Empty) return null;

        try
        {
            foreach (var enumerator in NativeEnumerators)
            {
                foreach (var instanceId in CfgMgr.GetDeviceInstanceIds(enumerator))
                {
                    if (!CfgMgr.TryLocateDevNode(instanceId, out var devInst)) continue;
                    if (!CfgMgr.TryGetGuid(devInst, CfgMgr.DeviceContainerIdKey, out var nodeContainer)) continue;
                    if (nodeContainer != containerId) continue;
                    if (CfgMgr.TryGetProblem(devInst, out var problem) && problem != 0) continue;

                    var level = CfgMgr.TryGetBatteryLevel(devInst);
                    if (level is not null) return level;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>诊断：cfgmgr32 视角下暴露电量的蓝牙/HID 设备节点（只读）。</summary>
    public static IReadOnlyList<PnpBatteryNode> EnumerateCfgMgrBatteryNodes()
    {
        var nodes = new List<PnpBatteryNode>();
        try
        {
            foreach (var enumerator in NativeEnumerators)
            {
                foreach (var instanceId in CfgMgr.GetDeviceInstanceIds(enumerator))
                {
                    if (!CfgMgr.TryLocateDevNode(instanceId, out var devInst)) continue;
                    var level = CfgMgr.TryGetBatteryLevel(devInst);
                    if (level is not int batteryLevel) continue;

                    var hasContainer = CfgMgr.TryGetGuid(devInst, CfgMgr.DeviceContainerIdKey, out var container);
                    nodes.Add(new PnpBatteryNode(instanceId, hasContainer ? container : Guid.Empty, batteryLevel));
                }
            }
        }
        catch
        {
        }

        return nodes;
    }

    /// <summary>诊断：把 <see cref="EnumerateCfgMgrBatteryNodes"/> 的结果格式化为可读文本。</summary>
    public static IReadOnlyList<string> DescribeCfgMgrBatteryNodes()
    {
        var lines = new List<string>();
        foreach (var node in EnumerateCfgMgrBatteryNodes())
        {
            var container = node.ContainerId == Guid.Empty ? "?" : node.ContainerId.ToString("D");
            var byContainer = node.ContainerId == Guid.Empty ? "-" : (TryReadWithCfgMgr(node.ContainerId)?.ToString() ?? "null");
            lines.Add($"{node.InstanceId} -> {node.Level}% (container={container}, CM 容器匹配读取={byContainer}%)");
        }

        return lines;
    }
}

/// <summary>cfgmgr32 视角下的一个带电量属性的设备节点。</summary>
public sealed record PnpBatteryNode(string InstanceId, Guid ContainerId, int Level);
