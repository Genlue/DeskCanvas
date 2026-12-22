using System.Diagnostics;
using System.Text;

namespace DeskCanvas.DataSources.Harness;

/// <summary>真实硬件模式：live（持续监听）、once（采样后退出）、diagnose（只读诊断）。</summary>
internal static class LiveRunner
{
    public static async Task<int> RunLiveAsync(int seconds, bool snapshotOnly)
    {
        Console.WriteLine("=== DeskCanvas 蓝牙数据源 · 实时 DeviceWatcher 模式 ===");
        Console.WriteLine("监听：经典蓝牙 + BLE 的 AssociationEndpoint；连接/断开由 System.Devices.Aep.IsConnected 事件驱动。");
        Console.WriteLine("电量：PnP DEVPKEY_Device_BatteryLevel 优先；读不到且 BLE 已连接时才走 GATT 0x180F/0x2A19。");
        Console.WriteLine();

        var process = Process.GetCurrentProcess();
        var startedAt = DateTimeOffset.Now;

        var adapter = await BluetoothAdapterDiagnostics.InspectAsync();
        Console.WriteLine($"蓝牙适配器：{adapter.Summary}");

        var options = new BluetoothBatteryDataSourceOptions();
        await using var dataSource = new BluetoothBatteryDataSource(options);
        var renderLock = new object();

        void Render(string reason)
        {
            lock (renderLock)
            {
                var devices = dataSource.CurrentDevices;
                Console.WriteLine();
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {reason} · 共 {devices.Count} 台设备 · state={dataSource.State}");
                if (devices.Count == 0)
                {
                    Console.WriteLine("    （当前没有已配对的蓝牙设备）");
                    return;
                }

                foreach (var d in devices)
                {
                    var battery = d.BatteryLevel is int level ? $"{level}%" : "未知";
                    var link = d.IsConnected ? "已连接" : "未连接";
                    Console.WriteLine($"    {(d.IsConnected ? "●" : "○")} {d.Name}  [{d.DeviceType}]  {link}  电量 {battery} ({d.BatterySource})  {d.Transport}");
                    Console.WriteLine($"        id={d.Id}");
                    Console.WriteLine($"        endpoints=[{string.Join(", ", d.EndpointIds)}]");
                    Console.WriteLine($"        lastUpdated={d.LastUpdated.ToLocalTime():HH:mm:ss.fff}  address={d.Address}");
                }
            }
        }

        dataSource.DiagnosticLogged += (_, line) => Console.WriteLine($"    · {line}");
        dataSource.StateChanged += (_, e) => Console.WriteLine($"  [状态] {e.State}{(string.IsNullOrEmpty(e.Error) ? string.Empty : "：" + e.Error)}");
        dataSource.DevicesChanged += (_, e) =>
        {
            var dispatchMs = Math.Max(0, (DateTimeOffset.UtcNow - e.Timestamp).TotalMilliseconds);
            var suffix = e.Device is not null ? $" · {e.Device.Name}" : string.Empty;
            Render($"#{e.Version} {e.Kind}{suffix}（事件派发 {dispatchMs:F1} ms）");
        };

        Console.WriteLine();
        Console.WriteLine("按 Ctrl+C 结束监听；连接或断开任意蓝牙设备，1~2 秒内应看到下方事件与列表变化。");
        dataSource.Start();
        Render("启动快照");

        if (seconds > 0)
        {
            Console.WriteLine($"\n将在 {seconds} 秒后自动结束……");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
        }
        else
        {
            using var cts = new CancellationTokenSource();
            ConsoleCancelEventHandler handler = (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
            Console.CancelKeyPress += handler;
            try
            {
                await Task.Delay(Timeout.Infinite, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Console.CancelKeyPress -= handler;
            }
        }

        if (snapshotOnly) Render("最终快照");

        await dataSource.StopAsync();
        Render("已停止");

        process.Refresh();
        var elapsed = DateTimeOffset.Now - startedAt;
        Console.WriteLine();
        Console.WriteLine($"运行时长 {elapsed.TotalSeconds:F1} s，本进程累计 CPU 时间 {process.TotalProcessorTime.TotalSeconds:F2} s（事件驱动，空闲时无轮询开销）。");
        Console.WriteLine("最近诊断日志：");
        foreach (var line in dataSource.GetRecentDiagnostics()) Console.WriteLine("  " + line);
        return 0;
    }

    public static async Task<int> RunDiagnoseAsync()
    {
        Console.WriteLine("=== DeskCanvas 蓝牙数据源 · 只读诊断 ===");
        var adapter = await BluetoothAdapterDiagnostics.InspectAsync();
        Console.WriteLine($"适配器：{adapter.Summary}");
        Console.WriteLine($"  HasAdapter={adapter.HasAdapter} IsEnabled={adapter.IsEnabled} Classic={adapter.IsClassicSupported} BLE={adapter.IsLowEnergySupported} RadioName={adapter.RadioName ?? "-"}");

        Console.WriteLine();
        Console.WriteLine("DeviceWatcher 订阅属性：");
        foreach (var property in WinRtBluetoothEndpointWatcher.RequestedProperties)
            Console.WriteLine("  " + property);

        Console.WriteLine();
        Console.WriteLine("PnP 电量 Property Key：");
        Console.WriteLine("  " + PnpBatteryProbe.BatteryLevelPropertyKey + "  (DEVPKEY_Device_BatteryLevel, DEVPROP_TYPE_BYTE, 0~100)");

        Console.WriteLine();
        Console.WriteLine("cfgmgr32 视角下暴露电量的蓝牙/HID 节点（只读，来自 CM_Get_DevNode_Property）：");
        var nodes = PnpBatteryProbe.EnumerateCfgMgrBatteryNodes();
        if (nodes.Count == 0) Console.WriteLine("  （未发现；本机可能没有可报告电量的蓝牙外设）");
        else foreach (var line in PnpBatteryProbe.DescribeCfgMgrBatteryNodes()) Console.WriteLine("  " + line);

        Console.WriteLine();
        Console.WriteLine("PnP 探针实际读取验证（只读；优先 WinRT 容器查询，失败退回 cfgmgr32）：");
        var probe = new PnpBatteryProbe();
        var containers = nodes.Select(n => n.ContainerId).Where(c => c != Guid.Empty).Distinct().Take(5).ToList();
        if (containers.Count == 0) Console.WriteLine("  （没有可验证的 ContainerId）");
        foreach (var container in containers)
        {
            var value = await probe.TryReadAsync(container.ToString("D"));
            Console.WriteLine($"  TryReadAsync({container:D}) = {(value is int v ? v + "%" : "null")}");
        }

        Console.WriteLine();
        Console.WriteLine("BLE Battery Service / Characteristic UUID：");
        Console.WriteLine($"  Service        {BleGattBatteryProbe.BatteryServiceUuid:D}");
        Console.WriteLine($"  Characteristic {BleGattBatteryProbe.BatteryLevelCharacteristicUuid:D}");
        return 0;
    }

    public static void PrintHelp()
    {
        var sb = new StringBuilder();
        sb.AppendLine("BluetoothDataSourceHarness — DeskCanvas.DataSources 蓝牙数据源演示 / 自测程序");
        sb.AppendLine();
        sb.AppendLine("用法：");
        sb.AppendLine("  dotnet run --project tools/BluetoothDataSourceHarness -c Debug -- <mode> [options]");
        sb.AppendLine();
        sb.AppendLine("模式：");
        sb.AppendLine("  live [--seconds N]   实时监听（默认，Ctrl+C 退出；--seconds 5 表示 5 秒后自动退出）");
        sb.AppendLine("  once [--seconds N]   采样 N 秒（默认 4 秒）后打印最终快照并退出");
        sb.AppendLine("  selftest             无硬件逻辑自测（注入假 watcher / 假 PnP / 假 GATT）");
        sb.AppendLine("  diagnose             只读诊断：适配器状态、订阅属性、cfgmgr 电池节点");
        sb.AppendLine("  help                 显示本帮助");
        Console.WriteLine(sb.ToString());
    }
}
