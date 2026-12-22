using System.Diagnostics;

namespace DeskCanvas.DataSources.Harness;

/// <summary>
/// 不依赖真实蓝牙硬件的逻辑自测：属性解析 / 分类 / ContainerId 聚合 / 多通道电量策略 /
/// 断开取消 / 同步上下文投递 / 故障降级 / 并发安全。
/// </summary>
internal static class SelfTests
{
    public static async Task<int> RunAsync()
    {
        Console.WriteLine("=== DeskCanvas.DataSources 蓝牙数据源 · 无硬件自测 ===");
        var runner = new TestRunner();

        runner.Run("PnP 属性值规范化 ExtractBatteryLevel", TestExtractBatteryLevel);
        runner.Run("PropertyParser 解析 AEP 属性包（含局部更新）", TestPropertyParser);
        runner.Run("Classifier 基于 CoD 分类", TestClassifierCod);
        runner.Run("Classifier 基于 BLE Appearance 分类", TestClassifierAppearance);
        runner.Run("Classifier 名称关键字兜底", TestClassifierNameFallback);
        runner.Run("CleanName 去除协议后缀", TestCleanName);
        await runner.RunAsync("Aggregator 按 ContainerId 去重合并多节点", TestAggregatorDeduplicatesByContainer);
        await runner.RunAsync("Aggregator 在线状态取容器内任意节点", TestAggregatorConnectedState);
        await runner.RunAsync("Aggregator 电量写入 / 去重 / 清空", TestAggregatorBattery);
        await runner.RunAsync("Aggregator 忽略空名/伪设备并清理空组", TestAggregatorSkipsAndCleans);
        await runner.RunAsync("DataSource 合并去重 + PnP 优先（不触发 GATT）", TestDataSourcePnpFirst);
        await runner.RunAsync("DataSource BLE GATT 兜底 + Notify + 断开释放 + 重连", TestDataSourceGattNotifyLifecycle);
        await runner.RunAsync("DataSource 断开状态绝不调用 PnP/GATT", TestDataSourceNoProbeWhenDisconnected);
        await runner.RunAsync("DataSource GATT 失败冷却与手动刷新绕过", TestDataSourceGattCooldown);
        await runner.RunAsync("DataSource 断开取消在途 GATT 且丢弃过期结果", TestDataSourceCancelInFlightGatt);
        await runner.RunAsync("DataSource 事件经同步上下文按 Version 递增投递", TestDataSourceEventOrdering);
        await runner.RunAsync("DataSource watcher 启动失败安全降级", TestDataSourceStartFault);
        await runner.RunAsync("DataSource watcher 中途中止状态处理", TestDataSourceMidRunFault);
        await runner.RunAsync("DataSource Stop 清理资源并忽略后续事件", TestDataSourceStopCleanup);
        await runner.RunAsync("Aggregator 并发压力（8 线程 × 25 设备）", TestAggregatorConcurrency);

        Console.WriteLine();
        Console.WriteLine($"结果：{runner.Passed} 通过，{runner.Failed} 失败");
        return runner.Failed == 0 ? 0 : 1;
    }

    // ==================== helpers ====================

    private static BluetoothBatteryDataSourceOptions FastOptions(CountingSynchronizationContext? context = null) => new()
    {
        BatteryRefreshInterval = TimeSpan.Zero,
        GattRetryDelay = TimeSpan.Zero,
        EventSynchronizationContext = context,
    };

    private static BluetoothEndpoint Classic(Guid container, string id, string name, bool connected = true, int? codMajor = null, int? codMinor = null) => new()
    {
        Id = id,
        Name = name,
        ContainerId = container,
        IsConnected = connected,
        Transport = BluetoothTransport.Classic,
        ClassOfDeviceMajor = codMajor,
        ClassOfDeviceMinor = codMinor,
        Address = "AA:BB:CC:DD:EE:FF",
        IsPaired = true,
    };

    private static BluetoothEndpoint Ble(Guid container, string id, string name, bool connected = true, int? appearance = null) => new()
    {
        Id = id,
        Name = name,
        ContainerId = container,
        IsConnected = connected,
        Transport = BluetoothTransport.LowEnergy,
        Appearance = appearance,
        Address = "11:22:33:44:55:66",
        IsPaired = true,
    };

    private static BluetoothEndpoint Update(string id, BluetoothTransport transport, bool connected) => new()
    {
        Id = id,
        Transport = transport,
        IsConnected = connected,
    };

    // ==================== pure logic tests ====================

    private static void TestExtractBatteryLevel()
    {
        Assert.Equal(100, PnpBatteryProbe.ExtractBatteryLevel((byte)100), "byte 100");
        Assert.Equal(0, PnpBatteryProbe.ExtractBatteryLevel((byte)0), "byte 0");
        Assert.Equal(55, PnpBatteryProbe.ExtractBatteryLevel((ushort)55), "ushort 55");
        Assert.Equal(77, PnpBatteryProbe.ExtractBatteryLevel(" 77 "), "string 77");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel((byte)101) is null, "101 超范围应忽略");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel((sbyte)-1) is null, "负数应忽略");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel((uint)150) is null, "uint 150 超范围应忽略");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel(null) is null, "null 应忽略");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel("abc") is null, "非数字字符串应忽略");
        Assert.True(PnpBatteryProbe.ExtractBatteryLevel(new object()) is null, "未知类型应忽略");
    }

    private static void TestPropertyParser()
    {
        var container = Guid.NewGuid();
        var props = new Dictionary<string, object>
        {
            ["System.Devices.Aep.IsConnected"] = true,
            ["System.Devices.Aep.ContainerId"] = container,
            ["System.Devices.Aep.DeviceAddress"] = "AA:BB:CC:DD:EE:FF",
            ["System.Devices.Aep.IsPaired"] = true,
            ["System.Devices.Aep.Bluetooth.Cod.Major"] = (ushort)4,
            ["System.Devices.Aep.Bluetooth.Cod.Minor"] = (ushort)6,
            ["System.Devices.Aep.Bluetooth.Le.Appearance"] = (ushort)0x03C1,
            ["System.Devices.ClassGuid"] = "audio-class-guid",
            ["System.Devices.Aep.ProtocolId"] = Guid.NewGuid(),
        };

        var ep = BluetoothPropertyParser.Parse("Bluetooth#BluetoothAA", " WH-1000XM4 ", props, BluetoothTransport.Classic);
        Assert.NotNull(ep, "解析结果不应为 null");
        Assert.Equal("WH-1000XM4", ep!.Name, "名称应去除首尾空白");
        Assert.Equal(true, ep.IsConnected, "IsConnected");
        Assert.Equal(container, ep.ContainerId, "ContainerId 应来自 Aep.ContainerId");
        Assert.Equal("AA:BB:CC:DD:EE:FF", ep.Address, "Address");
        Assert.Equal(4, ep.ClassOfDeviceMajor, "Cod.Major");
        Assert.Equal(6, ep.ClassOfDeviceMinor, "Cod.Minor");
        Assert.Equal(0x03C1, ep.Appearance, "Appearance");
        Assert.Equal(true, ep.IsPaired, "IsPaired");
        Assert.Equal("audio-class-guid", ep.ClassGuid, "ClassGuid");
        Assert.Equal(BluetoothTransport.Classic, ep.Transport, "Transport");

        // Updated 事件：只带变化属性，其余为 null，Name 为空表示未变化。
        var update = BluetoothPropertyParser.Parse(
            "Bluetooth#BluetoothAA",
            null,
            new Dictionary<string, object> { ["System.Devices.Aep.IsConnected"] = false },
            BluetoothTransport.Classic);
        Assert.NotNull(update, "局部更新应可解析");
        Assert.Equal(false, update!.IsConnected, "更新后的 IsConnected");
        Assert.Equal(string.Empty, update.Name, "局部分析 Name 应为空");
        Assert.True(update.ContainerId is null, "局部更新不含 ContainerId");
        Assert.True(update.ClassOfDeviceMajor is null, "局部更新不含 CoD");
        Assert.True(update.Appearance is null, "局部更新不含 Appearance");

        // 兼容 System.Devices.ContainerId（字符串带花括号）。
        var fallback = BluetoothPropertyParser.Parse(
            "ble-x",
            "Buds",
            new Dictionary<string, object> { ["System.Devices.ContainerId"] = container.ToString("B") },
            BluetoothTransport.LowEnergy);
        Assert.NotNull(fallback, "应可解析 System.Devices.ContainerId 回退");
        Assert.Equal(container, fallback!.ContainerId, "ContainerId 回退");

        Assert.True(BluetoothPropertyParser.Parse("", "x", null, BluetoothTransport.Classic) is null, "空 Id 应返回 null");
    }

    private static void TestClassifierCod()
    {
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.ClassifyByCod(4, 6), "CoD 4/6 耳机");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.ClassifyByCod(4, 2), "CoD 4/2 Hands-Free");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.ClassifyByCod(4, 4), "CoD 4/4 麦克风");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByCod(4, 9), "CoD 4/9 机顶盒不是耳机");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.ClassifyByCod(5, 1), "CoD 5/1 摇杆");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.ClassifyByCod(5, 2), "CoD 5/2 手柄");
        Assert.Equal(BluetoothDeviceType.Keyboard, BluetoothDeviceClassifier.ClassifyByCod(5, 16), "CoD 5/16 键盘");
        Assert.Equal(BluetoothDeviceType.Keyboard, BluetoothDeviceClassifier.ClassifyByCod(5, 48), "CoD 5/48 键鼠一体");
        Assert.Equal(BluetoothDeviceType.Mouse, BluetoothDeviceClassifier.ClassifyByCod(5, 32), "CoD 5/32 鼠标");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByCod(2, 1), "CoD 手机 → Other");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByCod(5, 0), "CoD 5/0 → Other");
    }

    private static void TestClassifierAppearance()
    {
        Assert.Equal(BluetoothDeviceType.Keyboard, BluetoothDeviceClassifier.ClassifyByAppearance(0x03C1), "Appearance HID Keyboard");
        Assert.Equal(BluetoothDeviceType.Mouse, BluetoothDeviceClassifier.ClassifyByAppearance(0x03C2), "Appearance HID Mouse");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.ClassifyByAppearance(0x03C3), "Appearance HID Joystick");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.ClassifyByAppearance(0x03C4), "Appearance HID Gamepad");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByAppearance(0x03C0), "Appearance Generic HID → Other");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.ClassifyByAppearance(0x0280), "Appearance Media Player → Headset");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByAppearance(0x00C0), "Appearance Watch → Other");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.ClassifyByAppearance(0), "Appearance 0 → Other");
    }

    private static void TestClassifierNameFallback()
    {
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.InferFromName("AirPods Pro"), "AirPods Pro");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.InferFromName("WH-1000XM4"), "WH-1000XM4");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.InferFromName("Redmi Buds 5"), "Redmi Buds 5");
        Assert.Equal(BluetoothDeviceType.Headset, BluetoothDeviceClassifier.InferFromName("漫步者 耳机"), "中文耳机");
        Assert.Equal(BluetoothDeviceType.Mouse, BluetoothDeviceClassifier.InferFromName("MX Master 3S"), "MX Master 3S");
        Assert.Equal(BluetoothDeviceType.Mouse, BluetoothDeviceClassifier.InferFromName("ThinkPad Bluetooth Mouse"), "蓝牙鼠标");
        Assert.Equal(BluetoothDeviceType.Keyboard, BluetoothDeviceClassifier.InferFromName("Keychron K8 Pro"), "Keychron K8 Pro");
        Assert.Equal(BluetoothDeviceType.Keyboard, BluetoothDeviceClassifier.InferFromName("罗技 键盘"), "中文键盘");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.InferFromName("Xbox Wireless Controller"), "Xbox 手柄");
        Assert.Equal(BluetoothDeviceType.Gamepad, BluetoothDeviceClassifier.InferFromName("北通 手柄"), "中文手柄");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.InferFromName("小米手环 8"), "手环 → Other");
        Assert.Equal(BluetoothDeviceType.Other, BluetoothDeviceClassifier.InferFromName(""), "空名称 → Other");
    }

    private static void TestCleanName()
    {
        Assert.Equal("WH-1000XM4", BluetoothDeviceClassifier.CleanName("WH-1000XM4 Hands-Free AG Audio"), "Hands-Free AG Audio 后缀");
        Assert.Equal("Jabra Evolve2 65", BluetoothDeviceClassifier.CleanName("Jabra Evolve2 65 Avrcp Transport"), "Avrcp Transport 后缀");
        Assert.Equal("Buds", BluetoothDeviceClassifier.CleanName("@oem12.inf,%btname%;Buds Stereo"), "资源标签 + Stereo 后缀");
        Assert.Equal("Speaker", BluetoothDeviceClassifier.CleanName("Speaker A2DP SNK"), "A2DP SNK 后缀");
        Assert.Equal("MX Master 3S", BluetoothDeviceClassifier.CleanName("MX Master 3S"), "普通名称保持不变");
        Assert.Equal(string.Empty, BluetoothDeviceClassifier.CleanName(null), "null 名称");
        Assert.True(BluetoothDeviceClassifier.IsGenericName("Bluetooth"), "Bluetooth 是伪设备名");
        Assert.True(BluetoothDeviceClassifier.IsGenericName("  "), "空白是伪设备名");
        Assert.False(BluetoothDeviceClassifier.IsGenericName("Bluetooth Speaker"), "Bluetooth Speaker 不是伪设备名");
    }

    // ==================== aggregator tests ====================

    private static Task TestAggregatorDeduplicatesByContainer()
    {
        var aggregator = new BluetoothDeviceAggregator();
        var container = Guid.NewGuid();
        var groupId = container.ToString("D");

        var first = aggregator.ApplyEndpoint(Classic(container, "classic-1", "WH-1000XM4", true, 4, 6));
        Assert.Equal(1, first.Count, "首个端点应产生 Added 变更");
        Assert.Equal(BluetoothDeviceChangeKind.Added, first[0].Kind, "Kind 应为 Added");
        Assert.True(first[0].BecameConnected, "应标记 BecameConnected");
        Assert.Equal(groupId, first[0].DeviceId, "逻辑设备 Id 必须是 ContainerId");
        var firstDevice = first[0].Device;
        Assert.NotNull(firstDevice, "Added 变更应携带设备");
        Assert.Equal(BluetoothDeviceType.Headset, firstDevice!.DeviceType, "CoD 4/6 → Headset");
        Assert.Equal(BluetoothTransport.Classic, firstDevice.Transport, "仅经典蓝牙端点");

        var second = aggregator.ApplyEndpoint(Ble(container, "ble-1", "WH-1000XM4", false, 0x03C1));
        Assert.Equal(1, second.Count, "同容器端点应合并，不产生新设备");
        Assert.Equal(BluetoothDeviceChangeKind.Updated, second[0].Kind, "应为 Updated");

        var snapshot = aggregator.GetSnapshot();
        Assert.Equal(1, snapshot.Count, "同一 ContainerId 的两个端点只能产生一张设备卡");
        var device = snapshot[0];
        Assert.Equal(groupId, device.Id, "Id 应为 ContainerId");
        Assert.Equal("WH-1000XM4", device.Name, "名称");
        Assert.Equal(2, device.EndpointIds.Count, "应包含两个端点");
        Assert.Equal(BluetoothDeviceType.Headset, device.DeviceType, "CoD(3) 应优先于 BLE Appearance(2)");
        Assert.True(device.IsConnected, "经典端点在线即在线");
        Assert.Equal(BluetoothTransport.DualMode, device.Transport, "经典 + BLE → DualMode");
        Assert.Equal("AA:BB:CC:DD:EE:FF", device.Address, "地址优先取已连接端点");
        return Task.CompletedTask;
    }

    private static Task TestAggregatorConnectedState()
    {
        var aggregator = new BluetoothDeviceAggregator();
        var container = Guid.NewGuid();

        aggregator.ApplyEndpoint(Classic(container, "classic-2", "Headset", true, 4, 6));
        aggregator.ApplyEndpoint(Ble(container, "ble-2", "Headset", true));

        // 断开经典端点，BLE 仍在线 → 仍判定为已连接。
        var changes = aggregator.ApplyEndpoint(Update("classic-2", BluetoothTransport.Classic, false));
        Assert.Equal(1, changes.Count, "应产生变更");
        Assert.False(changes[0].BecameDisconnected, "另一个端点仍在线，不应判定断开");
        Assert.True(aggregator.GetSnapshot()[0].IsConnected, "容器内任意端点在线即在线");

        // 断开 BLE 端点 → 全部离线。
        changes = aggregator.ApplyEndpoint(Update("ble-2", BluetoothTransport.LowEnergy, false));
        Assert.Equal(1, changes.Count, "应产生断开变更");
        Assert.True(changes[0].BecameDisconnected, "全部端点离线应标记 BecameDisconnected");
        Assert.False(aggregator.GetSnapshot()[0].IsConnected, "全部离线应为未连接");

        // 仅 BLE 重新连接 → 恢复在线。
        changes = aggregator.ApplyEndpoint(Update("ble-2", BluetoothTransport.LowEnergy, true));
        Assert.Equal(1, changes.Count, "应产生重连变更");
        Assert.True(changes[0].BecameConnected, "应标记 BecameConnected");
        Assert.True(aggregator.GetSnapshot()[0].IsConnected, "重连后在线");

        // 重复的相同更新不产生噪声。
        changes = aggregator.ApplyEndpoint(Update("ble-2", BluetoothTransport.LowEnergy, true));
        Assert.Equal(1, changes.Count, "无状态变化仍返回拓扑变更");
        Assert.False(changes[0].DeviceStateChanged, "状态未变化时 DeviceStateChanged 应为 false");
        return Task.CompletedTask;
    }

    private static Task TestAggregatorBattery()
    {
        var aggregator = new BluetoothDeviceAggregator();
        var container = Guid.NewGuid();
        var groupId = container.ToString("D");
        aggregator.ApplyEndpoint(Ble(container, "ble-3", "Buds", true));

        var before = aggregator.GetSnapshot()[0].LastUpdated;
        var applied = aggregator.ApplyBattery(groupId, 77, BluetoothBatterySource.Pnp);
        Assert.Equal(1, applied.Count, "电量变化应产生变更");
        var device = aggregator.GetSnapshot()[0];
        Assert.Equal(77, device.BatteryLevel, "电量 77");
        Assert.Equal(BluetoothBatterySource.Pnp, device.BatterySource, "来源 Pnp");
        Assert.True(device.LastUpdated >= before, "LastUpdated 应更新");

        var same = aggregator.ApplyBattery(groupId, 77, BluetoothBatterySource.Pnp);
        Assert.Equal(0, same.Count, "相同电量不应产生事件");

        var sourceUpgrade = aggregator.ApplyBattery(groupId, 77, BluetoothBatterySource.GattNotify);
        Assert.Equal(1, sourceUpgrade.Count, "电量来源变化应产生事件");
        Assert.Equal(BluetoothBatterySource.GattNotify, aggregator.GetSnapshot()[0].BatterySource, "来源升级为 GattNotify");

        Assert.Equal(0, aggregator.ApplyBattery(groupId, 101, BluetoothBatterySource.Pnp).Count, "越界电量应被拒绝");
        Assert.Equal(0, aggregator.ApplyBattery(groupId, -5, BluetoothBatterySource.Pnp).Count, "负电量应被拒绝");

        var cleared = aggregator.ApplyBattery(groupId, null, BluetoothBatterySource.None);
        Assert.Equal(1, cleared.Count, "清空电量应产生事件");
        Assert.True(aggregator.GetSnapshot()[0].BatteryLevel is null, "电量应清空");
        Assert.Equal(0, aggregator.ApplyBattery("missing-device", 50, BluetoothBatterySource.Pnp).Count, "不存在的设备应被忽略");
        return Task.CompletedTask;
    }

    private static Task TestAggregatorSkipsAndCleans()
    {
        var aggregator = new BluetoothDeviceAggregator();
        var container = Guid.NewGuid();
        var groupId = container.ToString("D");

        Assert.Equal(0, aggregator.ApplyEndpoint(Classic(container, "classic-4", "", true)).Count, "空名端点应被忽略");
        Assert.Equal(0, aggregator.ApplyEndpoint(Classic(container, "classic-5", "Bluetooth", true)).Count, "伪设备名应被忽略");
        Assert.Equal(0, aggregator.EndpointCount, "被忽略的端点不应进入聚合器");

        var added = aggregator.ApplyEndpoint(Classic(container, "classic-6", "Mouse", true, 5, 32));
        Assert.Equal(1, added.Count, "有效端点应 Added");
        aggregator.ApplyBattery(groupId, 50, BluetoothBatterySource.Pnp);

        var removed = aggregator.RemoveEndpoint("classic-6");
        Assert.Equal(1, removed.Count, "最后一个端点移除应产生 Removed 变更");
        Assert.Equal(BluetoothDeviceChangeKind.Removed, removed[0].Kind, "Kind 应为 Removed");
        Assert.True(removed[0].BecameDisconnected, "移除在线设备应标记 BecameDisconnected");
        Assert.Equal(0, aggregator.GetSnapshot().Count, "空组应被移除");

        aggregator.ApplyEndpoint(Classic(container, "classic-6", "Mouse", true, 5, 32));
        Assert.True(aggregator.GetSnapshot()[0].BatteryLevel is null, "设备重新出现时旧电量应已清理");
        Assert.Equal(0, aggregator.RemoveEndpoint("not-exist").Count, "移除不存在的端点应无变更");
        return Task.CompletedTask;
    }

    // ==================== data source tests ====================

    private static async Task TestDataSourcePnpFirst()
    {
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(88));
        var gatt = new FakeGattBatteryProbe();

        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);
        dataSource.Start();
        Assert.Equal(BluetoothDataSourceState.Running, dataSource.State, "Start 后应处于 Running");

        var container = Guid.NewGuid();
        var groupId = container.ToString("D");
        watcher.RaiseAdded(Classic(container, "classic-a", "WH-1000XM4", true, 4, 6));
        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices.Any(d => d.Id == groupId && d.BatteryLevel == 88),
            "PnP 电量应写入设备");

        watcher.RaiseAdded(Ble(container, "ble-a", "WH-1000XM4", true, 0x03C1));
        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices.FirstOrDefault()?.EndpointIds.Count == 2,
            "BLE 端点应合并进同一设备");
        await Task.Delay(200);

        var devices = dataSource.CurrentDevices;
        Assert.Equal(1, devices.Count, "不得出现重复的同名耳机卡片");
        var device = devices[0];
        Assert.Equal(BluetoothDeviceType.Headset, device.DeviceType, "CoD 优先于 BLE Appearance 与名称");
        Assert.Equal(BluetoothTransport.DualMode, device.Transport, "应聚合为 DualMode");
        Assert.Equal(88, device.BatteryLevel, "电量应保持 PnP 值 88");
        Assert.Equal(BluetoothBatterySource.Pnp, device.BatterySource, "来源应为 Pnp");
        Assert.Equal(0, gatt.Calls, "PnP 已读到电量时不得打开 GATT（0x180F）");
        Assert.True(pnp.Calls >= 1, "应至少调用一次 PnP 探针");

        await dataSource.StopAsync();
    }

    private static async Task TestDataSourceGattNotifyLifecycle()
    {
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(null));
        var sessions = new List<FakeGattSession>();
        var sessionLock = new object();
        var gatt = new FakeGattBatteryProbe((id, callback, _) =>
        {
            FakeGattSession session;
            lock (sessionLock)
            {
                session = new FakeGattSession
                {
                    DeviceId = id,
                    InitialLevel = sessions.Count == 0 ? 55 : 60,
                    NotifySubscribed = true,
                    Callback = callback,
                };
                sessions.Add(session);
            }

            return Task.FromResult<IGattBatterySession>(session);
        });

        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);
        dataSource.Start();

        var container = Guid.NewGuid();
        watcher.RaiseAdded(Classic(container, "classic-b", "Buds", true, 4, 6));
        watcher.RaiseAdded(Ble(container, "ble-b", "Buds", true));

        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices.FirstOrDefault()?.BatteryLevel == 55,
            "PnP 读不到时应回退 GATT 读取初值 55%");

        var device = dataSource.CurrentDevices[0];
        Assert.Equal(1, dataSource.CurrentDevices.Count, "经典 + BLE 端点合并为一台设备");
        Assert.Equal(BluetoothBatterySource.GattRead, device.BatterySource, "来源应为 GattRead");
        Assert.Equal(BluetoothTransport.DualMode, device.Transport, "传输应为 DualMode");
        Assert.Equal(1, gatt.Calls, "GATT 只应打开一次");
        Assert.Equal("ble-b", gatt.CallIds[0], "GATT 必须使用 BLE 端点 Id，而不是 ContainerId");

        FakeGattSession first;
        lock (sessionLock) first = sessions[0];
        first.Emit(54);
        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices[0].BatteryLevel == 54
                  && dataSource.CurrentDevices[0].BatterySource == BluetoothBatterySource.GattNotify,
            "Notify 推送应更新为 54%");

        // 仅 BLE 端点断开（经典端点仍在线）：设备仍算在线，但必须立刻释放 GATT 会话且不再探测。
        watcher.RaiseUpdated(Update("ble-b", BluetoothTransport.LowEnergy, false));
        await WaitHelper.UntilAsync(() => first.Disposed, "BLE 端点断开后必须立即释放 GATT 会话");
        await Task.Delay(120);
        Assert.True(dataSource.CurrentDevices[0].IsConnected, "经典端点仍在线时设备应保持在线");
        Assert.Equal(1, gatt.Calls, "BLE 端点断开后不得再次打开 GATT");

        // 经典端点也断开 → 全部离线；默认保留最后电量。
        watcher.RaiseUpdated(Update("classic-b", BluetoothTransport.Classic, false));
        await WaitHelper.UntilAsync(() => !dataSource.CurrentDevices[0].IsConnected, "两个端点都断开后应判定离线");
        await Task.Delay(180);
        Assert.Equal(54, dataSource.CurrentDevices[0].BatteryLevel, "断开后默认保留最后电量");
        Assert.Equal(1, gatt.Calls, "断开期间不得再次打开 GATT");

        // 仅 BLE 重新连接 → 重新读取 GATT（初值 60%）。
        watcher.RaiseUpdated(Update("ble-b", BluetoothTransport.LowEnergy, true));
        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices[0].IsConnected && dataSource.CurrentDevices[0].BatteryLevel == 60,
            "重连后应重新读取 GATT 得到 60%");
        Assert.Equal(2, gatt.Calls, "重连后应重新打开一次 GATT");

        FakeGattSession second;
        lock (sessionLock) second = sessions[1];
        second.Emit(59);
        await WaitHelper.UntilAsync(() => dataSource.CurrentDevices[0].BatteryLevel == 59, "重连后的 Notify 应更新为 59%");

        await dataSource.StopAsync();
        Assert.True(second.Disposed, "StopAsync 后必须释放 GATT 会话");
        Assert.Equal(0, dataSource.CurrentDevices.Count, "StopAsync 后设备列表应清空");
    }

    private static async Task TestDataSourceNoProbeWhenDisconnected()
    {
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(null));
        var gatt = new FakeGattBatteryProbe();

        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);
        dataSource.Start();

        var container = Guid.NewGuid();
        watcher.RaiseAdded(Ble(container, "ble-c", "Offline Buds", connected: false));
        await Task.Delay(260);
        Assert.Equal(1, dataSource.CurrentDevices.Count, "已配对但未连接的设备仍应出现在列表（IsConnected=false）");
        Assert.False(dataSource.CurrentDevices[0].IsConnected, "应为未连接");
        Assert.Equal(0, pnp.Calls, "未连接设备不得触发 PnP 探测");
        Assert.Equal(0, gatt.Calls, "未连接设备不得调用 FromIdAsync/GATT");

        watcher.RaiseUpdated(new BluetoothEndpoint
        {
            Id = "ble-c",
            Transport = BluetoothTransport.LowEnergy,
            IsConnected = false,
            Appearance = 0x03C2,
        });
        await Task.Delay(160);
        Assert.Equal(0, gatt.Calls, "未连接设备的属性更新也不得触发 GATT 探测");

        watcher.RaiseUpdated(Update("ble-c", BluetoothTransport.LowEnergy, true));
        await WaitHelper.UntilAsync(() => gatt.Calls == 1, "连接后应触发 GATT 兜底");
        Assert.True(pnp.Calls >= 1, "连接后先尝试 PnP");
    }

    private static async Task TestDataSourceGattCooldown()
    {
        var options = new BluetoothBatteryDataSourceOptions
        {
            BatteryRefreshInterval = TimeSpan.Zero,
            GattRetryDelay = TimeSpan.FromSeconds(30),
        };
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(null));
        var gatt = new FakeGattBatteryProbe((_, _, _) => Task.FromResult<IGattBatterySession>(new FakeGattSession
        {
            InitialLevel = null,
            NotifySubscribed = false,
            Error = "Battery service 0x180F unavailable (Unreachable).",
        }));

        await using var dataSource = new BluetoothBatteryDataSource(options, watcher, pnp, gatt);
        dataSource.Start();

        var container = Guid.NewGuid();
        watcher.RaiseAdded(Ble(container, "ble-d", "No Battery Service", true));
        await WaitHelper.UntilAsync(
            () => gatt.Calls == 1 && dataSource.GetRecentDiagnostics().Any(l => l.Contains("GATT battery unavailable")),
            "首次应尝试 PnP 与 GATT 并记录失败诊断");

        var pnpBefore = pnp.Calls;
        watcher.RaiseAdded(Classic(container, "classic-d", "No Battery Service", false, 4, 6));
        await WaitHelper.UntilAsync(() => pnp.Calls > pnpBefore, "拓扑更新应触发新的 PnP 探测");
        await Task.Delay(220);
        Assert.Equal(1, gatt.Calls, "GATT 失败冷却期内不应重复打开 GATT");

        await dataSource.RefreshAsync();
        Assert.Equal(2, gatt.Calls, "手动 RefreshAsync 应绕过冷却重试 GATT");
        Assert.True(pnp.Calls >= pnpBefore + 2, "RefreshAsync 应重新读取 PnP");
        Assert.True(dataSource.CurrentDevices[0].BatteryLevel is null, "GATT 失败时电量保持未知 null");
    }

    private static async Task TestDataSourceCancelInFlightGatt()
    {
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(null));
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatt = new FakeGattBatteryProbe(async (id, callback, ct) =>
        {
            started.TrySetResult(true);
            await release.Task.WaitAsync(ct).ConfigureAwait(false);
            return new FakeGattSession { InitialLevel = 42, NotifySubscribed = true, Callback = callback, DeviceId = id };
        });

        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);
        dataSource.Start();

        var container = Guid.NewGuid();
        watcher.RaiseAdded(Ble(container, "ble-e", "Slow Device", true));
        var completed = await Task.WhenAny(started.Task, Task.Delay(3000)) == started.Task;
        Assert.True(completed, "GATT 打开操作应开始");

        watcher.RaiseUpdated(Update("ble-e", BluetoothTransport.LowEnergy, false));
        await WaitHelper.UntilAsync(() => dataSource.CurrentDevices.Count == 1 && !dataSource.CurrentDevices[0].IsConnected, "设备应断开");

        release.TrySetResult(true);
        await Task.Delay(220);

        Assert.Equal(1, gatt.Calls, "断开不应触发新的 GATT 调用");
        Assert.True(dataSource.CurrentDevices[0].BatteryLevel is null, "断开后到达的过期 GATT 结果不得写入");
        Assert.False(gatt.CallIds.Count > 1, "GATT 调用次数应保持为 1");
    }

    private static async Task TestDataSourceEventOrdering()
    {
        var context = new CountingSynchronizationContext();
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(70));
        var gatt = new FakeGattBatteryProbe();

        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(context), watcher, pnp, gatt);
        var records = new List<(long Version, int Count, bool OnContext)>();
        var sync = new object();
        dataSource.DevicesChanged += (_, e) =>
        {
            lock (sync) records.Add((e.Version, e.Devices.Count, ReferenceEquals(SynchronizationContext.Current, context)));
        };
        // 第二个订阅者抛异常，不能影响第一个订阅者与数据源状态。
        dataSource.DevicesChanged += (_, _) => throw new InvalidOperationException("consumer boom");
        var stateEventsOnContext = new List<bool>();
        dataSource.StateChanged += (_, _) => { lock (sync) stateEventsOnContext.Add(ReferenceEquals(SynchronizationContext.Current, context)); };

        dataSource.Start();
        Assert.True(context.Posts >= 1, "StateChanged 也应经过 EventSynchronizationContext");
        lock (sync) Assert.True(stateEventsOnContext.Count > 0 && stateEventsOnContext.All(x => x), "StateChanged 必须在 EventSynchronizationContext 上执行");

        watcher.RaiseAdded(Classic(Guid.NewGuid(), "c1", "Dev A", true, 4, 6));
        watcher.RaiseAdded(Classic(Guid.NewGuid(), "c2", "Dev B", true, 5, 32));
        watcher.RaiseAdded(Classic(Guid.NewGuid(), "c3", "Dev C", true, 5, 16));

        await WaitHelper.UntilAsync(
            () =>
            {
                lock (sync)
                {
                    return records.Count > 0 && records[^1].Count == 3
                           && dataSource.CurrentDevices.Count == 3
                           && dataSource.CurrentDevices.All(d => d.BatteryLevel == 70);
                }
            },
            "3 台设备及电量应全部就绪");

        long[] versions;
        bool[] onContext;
        int lastCount;
        lock (sync)
        {
            versions = records.Select(r => r.Version).ToArray();
            onContext = records.Select(r => r.OnContext).ToArray();
            lastCount = records[^1].Count;
        }

        Assert.True(versions.Length >= 4, $"应收到多条事件（实际 {versions.Length} 条）");
        for (var i = 1; i < versions.Length; i++)
            Assert.True(versions[i] > versions[i - 1], $"事件 Version 必须严格递增：{versions[i - 1]} → {versions[i]}");
        Assert.True(onContext.All(x => x), "所有 DevicesChanged 事件都必须在 EventSynchronizationContext 上执行");
        Assert.Equal(3, lastCount, "最新事件应携带 3 台设备的完整快照");
        Assert.Equal(3, dataSource.CurrentDevices.Count, "CurrentDevices 应与事件快照一致");
    }

    private static async Task TestDataSourceStartFault()
    {
        var watcher = new FakeEndpointWatcher { StartException = new InvalidOperationException("no bluetooth radio") };
        var pnp = new FakePnpBatteryProbe();
        var gatt = new FakeGattBatteryProbe();
        await using var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);

        var states = new List<BluetoothDataSourceState>();
        dataSource.StateChanged += (_, e) => { lock (states) states.Add(e.State); };

        dataSource.Start(); // 不得抛异常
        Assert.Equal(BluetoothDataSourceState.Faulted, dataSource.State, "watcher 启动失败应进入 Faulted");
        Assert.Contains("no bluetooth radio", dataSource.LastError, "LastError 应包含失败原因");
        Assert.True(dataSource.GetRecentDiagnostics().Any(l => l.Contains("watcher start failed")), "应记录诊断日志");
        lock (states) Assert.True(states.Contains(BluetoothDataSourceState.Faulted), "应推送 Faulted 状态事件");
        Assert.Equal(0, dataSource.CurrentDevices.Count, "降级时设备列表为空");
        Assert.Equal(0, pnp.Calls, "故障时不应发起探测");

        await dataSource.StopAsync();
        Assert.Equal(BluetoothDataSourceState.Stopped, dataSource.State, "StopAsync 后应为 Stopped");
    }

    private static async Task TestDataSourceMidRunFault()
    {
        // 场景 1：底层 watcher 全部停止 → Faulted。
        var watcher = new FakeEndpointWatcher();
        await using (var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, new FakePnpBatteryProbe(), new FakeGattBatteryProbe()))
        {
            dataSource.Start();
            Assert.Equal(BluetoothDataSourceState.Running, dataSource.State, "启动后 Running");
            watcher.RaiseFault("BLE watcher was aborted by the system", stillRunning: false);
            Assert.Equal(BluetoothDataSourceState.Faulted, dataSource.State, "全部 watcher 停止后应进入 Faulted");
            Assert.Contains("aborted", dataSource.LastError, "LastError 应记录原因");
            await dataSource.StopAsync();
        }

        // 场景 2：仅一个 watcher 故障，另一个仍运行 → 保持 Running，仅记录错误。
        var watcher2 = new FakeEndpointWatcher();
        await using (var dataSource2 = new BluetoothBatteryDataSource(FastOptions(), watcher2, new FakePnpBatteryProbe(), new FakeGattBatteryProbe()))
        {
            dataSource2.Start();
            watcher2.RaiseFault("Classic watcher failed to start: COMException", stillRunning: true);
            Assert.Equal(BluetoothDataSourceState.Running, dataSource2.State, "仍有 watcher 运行时保持 Running");
            Assert.Contains("Classic watcher failed", dataSource2.LastError, "应记录局部故障");
            await dataSource2.StopAsync();
        }
    }

    private static async Task TestDataSourceStopCleanup()
    {
        var watcher = new FakeEndpointWatcher();
        var pnp = new FakePnpBatteryProbe((_, _) => Task.FromResult<int?>(88));
        var gatt = new FakeGattBatteryProbe();
        var dataSource = new BluetoothBatteryDataSource(FastOptions(), watcher, pnp, gatt);
        var events = new List<BluetoothDevicesChangedEventArgs>();
        dataSource.DevicesChanged += (_, e) => { lock (events) events.Add(e); };

        dataSource.Start();
        watcher.RaiseAdded(Classic(Guid.NewGuid(), "classic-h", "Device H", true, 4, 6));
        await WaitHelper.UntilAsync(
            () => dataSource.CurrentDevices.Count == 1 && dataSource.CurrentDevices[0].BatteryLevel == 88,
            "设备应连接并读到 PnP 电量 88%");

        await dataSource.StopAsync();
        Assert.Equal(BluetoothDataSourceState.Stopped, dataSource.State, "停止后状态");
        Assert.Equal(0, dataSource.CurrentDevices.Count, "停止后清空设备");
        Assert.Equal(1, watcher.StopCount, "应停止 watcher");

        BluetoothDevicesChangedEventArgs last;
        lock (events) last = events[^1];
        Assert.Equal(BluetoothDeviceChangeKind.Snapshot, last.Kind, "停止时应推送 Snapshot 事件");
        Assert.Equal(0, last.Devices.Count, "停止快照应为空");

        int eventCount;
        lock (events) eventCount = events.Count;
        watcher.RaiseAdded(Classic(Guid.NewGuid(), "classic-late", "Late Device", true));
        await Task.Delay(120);
        Assert.Equal(0, dataSource.CurrentDevices.Count, "停止后必须忽略 watcher 事件");
        lock (events) Assert.Equal(eventCount, events.Count, "停止后不应再推送事件");

        await dataSource.DisposeAsync();
        Assert.Equal(1, watcher.DisposeCount, "DisposeAsync 应释放 watcher");
        await dataSource.DisposeAsync(); // 幂等
        Assert.Equal(1, watcher.DisposeCount, "重复 Dispose 不应重复释放");
    }

    private static async Task TestAggregatorConcurrency()
    {
        var aggregator = new BluetoothDeviceAggregator();
        const int workers = 8;
        const int perWorker = 25;
        var containers = new System.Collections.Concurrent.ConcurrentBag<Guid>();

        var addTasks = Enumerable.Range(0, workers).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < perWorker; i++)
            {
                var container = Guid.NewGuid();
                containers.Add(container);
                var name = $"Device {worker}-{i}";
                aggregator.ApplyEndpoint(new BluetoothEndpoint
                {
                    Id = $"classic-{worker}-{i}",
                    Name = name,
                    ContainerId = container,
                    IsConnected = true,
                    Transport = BluetoothTransport.Classic,
                    ClassOfDeviceMajor = 5,
                    ClassOfDeviceMinor = 32,
                });
                aggregator.ApplyEndpoint(new BluetoothEndpoint
                {
                    Id = $"ble-{worker}-{i}",
                    Name = name,
                    ContainerId = container,
                    IsConnected = false,
                    Transport = BluetoothTransport.LowEnergy,
                    Appearance = 0x03C2,
                });
                aggregator.ApplyBattery(container.ToString("D"), (worker * 10 + i) % 100, BluetoothBatterySource.Pnp);
                _ = aggregator.GetSnapshot();
            }
        })).ToArray();

        // 同时并发读快照，验证读写不互相破坏。
        var readers = Enumerable.Range(0, 4).Select(readerIndex => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                var snapshotDuringWrites = aggregator.GetSnapshot();
                _ = snapshotDuringWrites.Count;
            }
        })).ToArray();

        await Task.WhenAll(addTasks.Concat(readers));

        var snapshot = aggregator.GetSnapshot();
        Assert.Equal(workers * perWorker, snapshot.Count, "并发写入后设备数量应正确");
        Assert.True(snapshot.All(d => d.IsConnected && d.BatteryLevel is not null), "所有设备应在线且带电量");
        Assert.True(snapshot.All(d => d.EndpointIds.Count == 2), "每台设备应聚合 2 个端点");
        Assert.True(snapshot.All(d => d.DeviceType == BluetoothDeviceType.Mouse), "所有端点应分类为 Mouse");
        Assert.Equal(workers * perWorker * 2, aggregator.EndpointCount, "端点总数");

        var containerList = containers.ToArray();
        await Task.WhenAll(containerList.Select(c => Task.Run(() =>
        {
            var groupId = c.ToString("D");
            aggregator.ApplyBattery(groupId, 42, BluetoothBatterySource.Pnp);
            Assert.Equal(2, aggregator.GetEndpoints(groupId).Count, "每组应有 2 个端点");
        })));

        await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < perWorker; i++) aggregator.RemoveEndpoint($"ble-{worker}-{i}");
        })));
        Assert.Equal(workers * perWorker, aggregator.GetSnapshot().Count, "移除 BLE 端点后设备仍应由经典端点维持");

        await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < perWorker; i++) aggregator.RemoveEndpoint($"classic-{worker}-{i}");
        })));
        Assert.Equal(0, aggregator.GetSnapshot().Count, "全部端点移除后设备列表应为空");
        Assert.Equal(0, aggregator.EndpointCount, "端点应全部清理");
    }

    // ==================== runner ====================

    private sealed class TestRunner
    {
        public int Passed { get; private set; }

        public int Failed { get; private set; }

        public void Run(string name, Action test)
            => RunAsync(name, () =>
            {
                test();
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

        public async Task RunAsync(string name, Func<Task> test)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await test().ConfigureAwait(false);
                Passed++;
                Console.WriteLine($"  [PASS] {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                Failed++;
                Console.WriteLine($"  [FAIL] {name} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
            }
        }
    }
}
