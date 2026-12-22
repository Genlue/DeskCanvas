using System.Diagnostics.CodeAnalysis;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 聚合器内部产生的一次逻辑设备变更。
/// <see cref="DeviceStateChanged"/> 为 false 表示只是同一容器内的端点组成变化
/// （例如新增了第二个传输通道的子节点），设备对外的可见状态没有改变，无需推送事件。
/// </summary>
public readonly record struct BluetoothDeviceChange(
    BluetoothDeviceChangeKind Kind,
    string DeviceId,
    BluetoothDeviceInfo? Device,
    BluetoothDeviceInfo? Previous,
    bool DeviceStateChanged,
    bool BecameConnected,
    bool BecameDisconnected,
    bool EndpointsChanged);

/// <summary>
/// 按 System.Devices.ContainerId 聚合蓝牙端点，生成逻辑设备：
/// <list type="bullet">
/// <item>在线状态：容器内任意子节点 IsConnected == true 即判定为已连接；</item>
/// <item>名称：清理协议后缀后，优先取已连接端点的名称；</item>
/// <item>类型：CoD → BLE Appearance → 名称关键字兜底；</item>
/// <item>电量：由上层通过 <see cref="ApplyBattery"/> 写入（多通道读取策略在数据源层）。</item>
/// </list>
/// 纯状态机，线程安全，不触碰 WinRT，可直接单元测试。
/// </summary>
public sealed class BluetoothDeviceAggregator
{
    private readonly object sync = new();
    private readonly Dictionary<string, BluetoothEndpoint> endpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BatteryState> batteries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> lastUpdated = new(StringComparer.Ordinal);
    private readonly TimeProvider timeProvider;

    private sealed record BatteryState(int? Level, BluetoothBatterySource Source);

    public BluetoothDeviceAggregator(TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int EndpointCount
    {
        get { lock (sync) return endpoints.Count; }
    }

    /// <summary>
    /// 新增或合并一个端点（Added / Updated 共用）。返回受影响的逻辑设备变更（0~2 条；
    /// 首次拿到 ContainerId 导致分组迁移时可能同时影响旧组与新组）。
    /// </summary>
    public IReadOnlyList<BluetoothDeviceChange> ApplyEndpoint(BluetoothEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (string.IsNullOrWhiteSpace(endpoint.Id)) return [];

        lock (sync)
        {
            endpoints.TryGetValue(endpoint.Id, out var existing);

            BluetoothEndpoint merged;
            if (existing is null)
            {
                // Added 缺少名称或是 Windows 伪设备时丢弃，避免出现无意义卡片。
                if (string.IsNullOrWhiteSpace(endpoint.Name) || BluetoothDeviceClassifier.IsGenericName(endpoint.Name))
                    return [];
                merged = Normalize(endpoint);
            }
            else
            {
                merged = Merge(existing, endpoint);
            }

            var oldGroup = existing is null ? null : GroupKey(existing);
            var newGroup = GroupKey(merged);

            var previousOld = oldGroup is null ? null : BuildDeviceLocked(oldGroup, GetStampLocked(oldGroup));
            var previousNew = oldGroup == newGroup ? previousOld : BuildDeviceLocked(newGroup, GetStampLocked(newGroup));

            if (existing is null) endpoints.Add(merged.Id, merged);
            else endpoints[merged.Id] = merged;

            var changes = new List<BluetoothDeviceChange>(2);

            if (oldGroup is not null && oldGroup != newGroup)
            {
                var oldChange = FinishChangeLocked(oldGroup, previousOld, endpointsChanged: true);
                if (oldChange is not null) changes.Add(oldChange.Value);
            }

            var newChange = FinishChangeLocked(newGroup, previousNew, endpointsChanged: true);
            if (newChange is not null) changes.Add(newChange.Value);

            return changes;
        }
    }

    /// <summary>移除一个端点；若其所在容器已无任何子节点，则逻辑设备被移除（Kind = Removed）。</summary>
    public IReadOnlyList<BluetoothDeviceChange> RemoveEndpoint(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return [];

        lock (sync)
        {
            if (!endpoints.TryGetValue(endpointId, out var existing)) return [];

            var group = GroupKey(existing);
            var previous = BuildDeviceLocked(group, GetStampLocked(group));
            endpoints.Remove(endpointId);

            var change = FinishChangeLocked(group, previous, endpointsChanged: true);
            return change is null ? [] : [change.Value];
        }
    }

    /// <summary>
    /// 写入某逻辑设备的电量。level 为 null 表示清空。值未变化时返回空列表（不产生噪声事件）。
    /// </summary>
    public IReadOnlyList<BluetoothDeviceChange> ApplyBattery(string deviceId, int? level, BluetoothBatterySource source)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return [];
        if (level is < 0 or > 100) return [];
        if (level is null) source = BluetoothBatterySource.None;

        lock (sync)
        {
            var previous = BuildDeviceLocked(deviceId, GetStampLocked(deviceId));
            if (previous is null) return [];

            if (batteries.TryGetValue(deviceId, out var existing) && existing.Level == level && existing.Source == source)
                return [];

            if (level is null) batteries.Remove(deviceId);
            else batteries[deviceId] = new BatteryState(level.Value, source);

            var change = FinishChangeLocked(deviceId, previous, endpointsChanged: false);
            return change is null ? [] : [change.Value];
        }
    }

    /// <summary>当前全部逻辑设备的不可变快照：已连接优先，其次按名称、Id 排序。</summary>
    public IReadOnlyList<BluetoothDeviceInfo> GetSnapshot()
    {
        lock (sync)
        {
            if (endpoints.Count == 0) return Array.Empty<BluetoothDeviceInfo>();

            var groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (var endpoint in endpoints.Values) groups.Add(GroupKey(endpoint));

            var list = new List<BluetoothDeviceInfo>(groups.Count);
            foreach (var group in groups)
            {
                var device = BuildDeviceLocked(group, GetStampLocked(group));
                if (device is not null) list.Add(device);
            }

            list.Sort(CompareDevices);
            return list.Count == 0 ? Array.Empty<BluetoothDeviceInfo>() : list;
        }
    }

    /// <summary>读取某逻辑设备当前包含的原始端点（按端点 Id 排序）。</summary>
    public IReadOnlyList<BluetoothEndpoint> GetEndpoints(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return Array.Empty<BluetoothEndpoint>();

        lock (sync)
        {
            List<BluetoothEndpoint>? members = null;
            foreach (var endpoint in endpoints.Values)
            {
                if (!string.Equals(GroupKey(endpoint), deviceId, StringComparison.Ordinal)) continue;
                (members ??= new List<BluetoothEndpoint>()).Add(endpoint);
            }

            if (members is null) return Array.Empty<BluetoothEndpoint>();
            members.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
            return members;
        }
    }

    public bool TryGetDevice(string deviceId, [NotNullWhen(true)] out BluetoothDeviceInfo? device)
    {
        device = null;
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        lock (sync)
        {
            device = BuildDeviceLocked(deviceId, GetStampLocked(deviceId));
            return device is not null;
        }
    }

    /// <summary>清空全部状态（数据源停止时调用）。</summary>
    public void Clear()
    {
        lock (sync)
        {
            endpoints.Clear();
            batteries.Clear();
            lastUpdated.Clear();
        }
    }

    // ==================== Internal state machine (call under sync) ====================

    private static string GroupKey(BluetoothEndpoint endpoint)
        => endpoint.ContainerId is Guid containerId ? containerId.ToString("D") : endpoint.Id;

    private static BluetoothEndpoint Normalize(BluetoothEndpoint endpoint) => endpoint with
    {
        Id = endpoint.Id.Trim(),
        Name = endpoint.Name.Replace("\0", string.Empty).Trim(),
        Address = endpoint.Address.Trim(),
    };

    private static BluetoothEndpoint Merge(BluetoothEndpoint existing, BluetoothEndpoint update)
    {
        return existing with
        {
            Name = !string.IsNullOrWhiteSpace(update.Name)
                ? update.Name.Replace("\0", string.Empty).Trim()
                : existing.Name,
            IsConnected = update.IsConnected ?? existing.IsConnected,
            ContainerId = existing.ContainerId ?? update.ContainerId,
            Address = !string.IsNullOrWhiteSpace(update.Address) ? update.Address.Trim() : existing.Address,
            Transport = update.Transport != BluetoothTransport.Unknown ? update.Transport : existing.Transport,
            ClassOfDeviceMajor = update.ClassOfDeviceMajor ?? existing.ClassOfDeviceMajor,
            ClassOfDeviceMinor = update.ClassOfDeviceMinor ?? existing.ClassOfDeviceMinor,
            Appearance = update.Appearance ?? existing.Appearance,
            IsPaired = update.IsPaired ?? existing.IsPaired,
            ClassGuid = update.ClassGuid ?? existing.ClassGuid,
        };
    }

    private DateTimeOffset GetStampLocked(string groupKey)
        => lastUpdated.TryGetValue(groupKey, out var stamp) ? stamp : timeProvider.GetUtcNow();

    /// <summary>在端点表已更新后，对比变更前后并生成结果；同时维护 LastUpdated / 清理空组。</summary>
    private BluetoothDeviceChange? FinishChangeLocked(string groupKey, BluetoothDeviceInfo? previous, bool endpointsChanged)
    {
        var stamp = GetStampLocked(groupKey);
        var current = BuildDeviceLocked(groupKey, stamp);

        if (previous is null && current is null) return null;

        var kind = previous is null
            ? BluetoothDeviceChangeKind.Added
            : current is null
                ? BluetoothDeviceChangeKind.Removed
                : BluetoothDeviceChangeKind.Updated;

        var stateChanged = previous is null || current is null || !Equivalent(previous, current);
        if (stateChanged && current is not null)
        {
            var now = timeProvider.GetUtcNow();
            current = current with { LastUpdated = now };
            lastUpdated[groupKey] = now;
        }

        if (current is null)
        {
            batteries.Remove(groupKey);
            lastUpdated.Remove(groupKey);
        }

        if (!stateChanged && !endpointsChanged) return null;

        var becameConnected = current is { IsConnected: true } && previous?.IsConnected != true;
        var becameDisconnected = previous is { IsConnected: true } && current?.IsConnected != true;

        return new BluetoothDeviceChange(
            kind,
            groupKey,
            current,
            previous,
            stateChanged,
            becameConnected,
            becameDisconnected,
            endpointsChanged);
    }

    private BluetoothDeviceInfo? BuildDeviceLocked(string groupKey, DateTimeOffset timestamp)
    {
        List<BluetoothEndpoint>? members = null;
        foreach (var endpoint in endpoints.Values)
        {
            if (!string.Equals(GroupKey(endpoint), groupKey, StringComparison.Ordinal)) continue;
            (members ??= new List<BluetoothEndpoint>()).Add(endpoint);
        }

        if (members is null) return null;
        members.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));

        var isConnected = false;
        var transport = BluetoothTransport.Unknown;
        foreach (var endpoint in members)
        {
            if (endpoint.IsConnected == true) isConnected = true;
            transport |= endpoint.Transport;
        }

        batteries.TryGetValue(groupKey, out var battery);
        var endpointIds = new string[members.Count];
        for (var i = 0; i < members.Count; i++) endpointIds[i] = members[i].Id;

        return new BluetoothDeviceInfo
        {
            Id = groupKey,
            Name = SelectName(members),
            DeviceType = BluetoothDeviceClassifier.ClassifyGroup(members),
            IsConnected = isConnected,
            BatteryLevel = battery?.Level,
            BatterySource = battery?.Source ?? BluetoothBatterySource.None,
            LastUpdated = timestamp,
            Address = SelectAddress(members),
            Transport = transport,
            EndpointIds = endpointIds,
        };
    }

    private static string SelectName(List<BluetoothEndpoint> members)
    {
        // 清理协议后缀后：已连接端点的名称优先，其次更长的名称，最后按名称/Id 保证确定性。
        var ordered = members
            .Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .Select(e => new { Name = BluetoothDeviceClassifier.CleanName(e.Name), Connected = e.IsConnected == true, e.Id })
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .OrderByDescending(c => c.Connected)
            .ThenByDescending(c => c.Name.Length)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.Ordinal);

        var best = ordered.FirstOrDefault();
        return best is not null ? best.Name : BluetoothDeviceClassifier.CleanName(members[0].Name);
    }

    private static string SelectAddress(List<BluetoothEndpoint> members)
    {
        var address = members
            .Where(e => !string.IsNullOrWhiteSpace(e.Address))
            .OrderByDescending(e => e.IsConnected == true)
            .Select(e => e.Address)
            .FirstOrDefault();

        return address ?? string.Empty;
    }

    private static bool Equivalent(BluetoothDeviceInfo a, BluetoothDeviceInfo b)
        => string.Equals(a.Name, b.Name, StringComparison.Ordinal)
           && a.DeviceType == b.DeviceType
           && a.IsConnected == b.IsConnected
           && a.BatteryLevel == b.BatteryLevel
           && a.BatterySource == b.BatterySource
           && a.Transport == b.Transport
           && string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase);

    private static int CompareDevices(BluetoothDeviceInfo a, BluetoothDeviceInfo b)
    {
        var byConnected = b.IsConnected.CompareTo(a.IsConnected);
        if (byConnected != 0) return byConnected;

        var byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        if (byName != 0) return byName;

        return string.CompareOrdinal(a.Id, b.Id);
    }
}
