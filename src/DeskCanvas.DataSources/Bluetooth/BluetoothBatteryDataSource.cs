using System.Globalization;

namespace DeskCanvas.DataSources.Bluetooth;

/// <summary>
/// 基于 DeviceWatcher 事件驱动的蓝牙设备与电量监控数据源（参考 zonnedev/bluetooth-battery-indicator）：
/// <list type="number">
/// <item>监听：<see cref="WinRtBluetoothEndpointWatcher"/> 同时监听经典蓝牙与 BLE 的 AEP 端点；</item>
/// <item>聚合：<see cref="BluetoothDeviceAggregator"/> 按 ContainerId 合并同一物理设备的多个子节点；</item>
/// <item>电量：PnP 属性 DEVPKEY_Device_BatteryLevel 优先，读不到且 BLE 已连接时才走 GATT 0x180F/0x2A19
/// （支持 Notify 则订阅主动推送），所有临时 WinRT 对象用完立即释放。</item>
/// </list>
/// 所有底层调用都在后台线程执行；事件可按 <see cref="BluetoothBatteryDataSourceOptions.EventSynchronizationContext"/>
/// 切到 UI 线程，并严格按 Version 递增顺序投递。不依赖任何 Avalonia / Widgets 类型。
/// </summary>
public sealed class BluetoothBatteryDataSource : IBluetoothBatteryDataSource, IAsyncDisposable
{
    private const int MaxDiagnosticLines = 100;

    private readonly BluetoothBatteryDataSourceOptions options;
    private readonly TimeProvider timeProvider;
    private readonly IBluetoothEndpointWatcher watcher;
    private readonly IPnpBatteryProbe pnpProbe;
    private readonly IGattBatteryProbe gattProbe;
    private readonly BluetoothDeviceAggregator aggregator;

    private readonly object gate = new();
    private readonly object raiseGate = new();
    private readonly Dictionary<string, DeviceRuntime> runtimes = new(StringComparer.Ordinal);
    private readonly Queue<string> diagnostics = new();

    private BluetoothDataSourceState state = BluetoothDataSourceState.Created;
    private string? lastError;
    private bool running;
    private bool disposed;
    private CancellationTokenSource? refreshLoopCts;
    private Task? refreshLoopTask;
    private long versionCounter;
    private long lastRaisedVersion;

    private sealed class DeviceRuntime
    {
        public bool RefreshRequested;
        public bool WorkerRunning;
        public Task? WorkerTask;
        public CancellationTokenSource? SessionCts;
        public IGattBatterySession? GattSession;
        public string? GattSessionEndpointId;

        /// <summary>当前正在 GATT 打开流程中的 BLE 端点 Id（用于端点断开时精确取消在途操作）。</summary>
        public string? ActiveProbeBleEndpointId;

        public bool ForceNextGatt;
        public DateTimeOffset NextGattAttemptUtc = DateTimeOffset.MinValue;
    }

    private readonly record struct PublishItem(long Version, BluetoothDevicesChangedEventArgs Args);

    public BluetoothBatteryDataSource(BluetoothBatteryDataSourceOptions? options = null)
        : this(options, watcher: null, pnpProbe: null, gattProbe: null)
    {
    }

    /// <summary>可注入测试替身的构造函数；生产环境传 null 即使用真实 WinRT / PnP / GATT 实现。</summary>
    public BluetoothBatteryDataSource(
        BluetoothBatteryDataSourceOptions? options,
        IBluetoothEndpointWatcher? watcher,
        IPnpBatteryProbe? pnpProbe,
        IGattBatteryProbe? gattProbe)
    {
        this.options = options ?? new BluetoothBatteryDataSourceOptions();
        this.options.Validate();
        timeProvider = this.options.TimeProvider;
        aggregator = new BluetoothDeviceAggregator(timeProvider);
        this.watcher = watcher ?? new WinRtBluetoothEndpointWatcher();
        this.pnpProbe = pnpProbe ?? new PnpBatteryProbe();
        this.gattProbe = gattProbe ?? new BleGattBatteryProbe(this.options.EnableGattNotifications);
    }

    public BluetoothDataSourceState State
    {
        get { lock (gate) return state; }
    }

    public string? LastError
    {
        get { lock (gate) return lastError; }
    }

    public IReadOnlyList<BluetoothDeviceInfo> CurrentDevices => aggregator.GetSnapshot();

    public event EventHandler<BluetoothDevicesChangedEventArgs>? DevicesChanged;

    public event EventHandler<BluetoothDataSourceStateChangedEventArgs>? StateChanged;

    public event EventHandler<string>? DiagnosticLogged;

    // ==================== Lifecycle ====================

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running && state == BluetoothDataSourceState.Running) return;
            running = true;
            state = BluetoothDataSourceState.Running;
            lastError = null;
        }

        HookWatcher();

        try
        {
            watcher.Start();
        }
        catch (Exception ex)
        {
            UnhookWatcher();
            lock (gate)
            {
                running = false;
                state = BluetoothDataSourceState.Faulted;
                lastError = Describe(ex);
            }

            AddDiagnostic($"watcher start failed: {Describe(ex)}");
            RaiseStateChanged();
            return;
        }

        if (!watcher.IsRunning)
        {
            bool changedState;
            UnhookWatcher();
            lock (gate)
            {
                running = false;
                changedState = state != BluetoothDataSourceState.Faulted;
                state = BluetoothDataSourceState.Faulted;
                lastError ??= "No Bluetooth watcher became active (no adapter, radio off, or access denied).";
            }

            AddDiagnostic($"watcher inactive after start: {lastError}");
            if (changedState) RaiseStateChanged();
            return;
        }

        if (options.BatteryRefreshInterval > TimeSpan.Zero)
        {
            var cts = new CancellationTokenSource();
            lock (gate)
            {
                refreshLoopCts = cts;
                refreshLoopTask = Task.Run(() => RefreshLoopAsync(cts.Token));
            }
        }

        AddDiagnostic("data source started (DeviceWatcher: Classic + BLE)");
        RaiseStateChanged();
    }

    public async Task StopAsync()
    {
        var (workers, publishEmpty, changed) = StopCore();
        if (publishEmpty) RaiseSnapshot();
        if (workers.Length > 0)
        {
            try { await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* best-effort drain on shutdown */ }
        }

        if (changed) RaiseStateChanged();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }

        var (_, publishEmpty, _) = StopCore();
        if (publishEmpty) RaiseSnapshot();
        try { watcher.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }

        var (workers, publishEmpty, _) = StopCore();
        if (publishEmpty) RaiseSnapshot();
        if (workers.Length > 0)
        {
            try { await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { }
        }

        try { watcher.Dispose(); } catch { }
    }

    /// <summary>强制对所有已连接设备重读一次电量（绕过 GATT 冷却），并等待本轮后台探测结束。</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var tasks = new List<Task>();
        lock (gate)
        {
            if (!running) return;

            var snapshot = aggregator.GetSnapshot();
            foreach (var device in snapshot)
            {
                if (!device.IsConnected) continue;
                RequestBatteryRefreshLocked(device.Id, force: true);
            }

            foreach (var device in snapshot)
            {
                if (!device.IsConnected) continue;
                if (runtimes.TryGetValue(device.Id, out var rt) && rt.WorkerTask is { } task)
                    tasks.Add(task);
            }
        }

        if (tasks.Count == 0) return;
        try
        {
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 单设备探测失败已记录诊断日志，不影响其他设备。
        }
    }

    public IReadOnlyList<string> GetRecentDiagnostics()
    {
        lock (gate) return diagnostics.ToArray();
    }

    private (Task[] Workers, bool PublishEmpty, bool StateChanged) StopCore()
    {
        CancellationTokenSource? loopCts;
        Task? loopTask;
        var sessions = new List<IGattBatterySession>();
        var ctsList = new List<CancellationTokenSource>();
        var workerTasks = new List<Task>();
        bool hadDevices;
        bool changed;

        lock (gate)
        {
            changed = state != BluetoothDataSourceState.Stopped;
            if (!running && state == BluetoothDataSourceState.Stopped)
                return (Array.Empty<Task>(), false, false);

            running = false;
            state = BluetoothDataSourceState.Stopped;
            loopCts = refreshLoopCts;
            refreshLoopCts = null;
            loopTask = refreshLoopTask;
            refreshLoopTask = null;

            foreach (var rt in runtimes.Values)
            {
                rt.RefreshRequested = false;
                if (rt.GattSession is { } session)
                {
                    sessions.Add(session);
                    rt.GattSession = null;
                    rt.GattSessionEndpointId = null;
                }

                if (rt.SessionCts is { } cts)
                {
                    ctsList.Add(cts);
                    rt.SessionCts = null;
                }

                if (rt.WorkerTask is { } task) workerTasks.Add(task);
            }

            runtimes.Clear();
            hadDevices = aggregator.GetSnapshot().Count > 0;
            aggregator.Clear();
        }

        UnhookWatcher();
        try { watcher.Stop(); } catch { }
        try { loopCts?.Cancel(); } catch { }
        if (loopTask is not null) workerTasks.Add(loopTask);

        foreach (var cts in ctsList)
        {
            try { cts.Cancel(); } catch { }
        }

        foreach (var session in sessions)
        {
            try { session.Dispose(); } catch { }
        }

        AddDiagnostic("data source stopped");
        return (workerTasks.ToArray(), hadDevices, changed);
    }

    // ==================== Watcher events ====================

    private void HookWatcher()
    {
        watcher.EndpointAdded += OnEndpointAdded;
        watcher.EndpointUpdated += OnEndpointUpdated;
        watcher.EndpointRemoved += OnEndpointRemoved;
        watcher.WatcherFaulted += OnWatcherFaulted;
    }

    private void UnhookWatcher()
    {
        watcher.EndpointAdded -= OnEndpointAdded;
        watcher.EndpointUpdated -= OnEndpointUpdated;
        watcher.EndpointRemoved -= OnEndpointRemoved;
        watcher.WatcherFaulted -= OnWatcherFaulted;
    }

    private void OnEndpointAdded(object? sender, BluetoothEndpoint endpoint) => HandleEndpointChanged(endpoint);

    private void OnEndpointUpdated(object? sender, BluetoothEndpoint endpoint) => HandleEndpointChanged(endpoint);

    private void OnEndpointRemoved(object? sender, string endpointId)
    {
        IReadOnlyList<BluetoothDeviceChange> changes;
        lock (gate)
        {
            if (!running) return;
            changes = aggregator.RemoveEndpoint(endpointId);
        }

        ProcessAggregatorChanges(changes, fromEndpoint: true);
    }

    private void HandleEndpointChanged(BluetoothEndpoint endpoint)
    {
        IReadOnlyList<BluetoothDeviceChange> changes;
        lock (gate)
        {
            if (!running) return;
            changes = aggregator.ApplyEndpoint(endpoint);
        }

        ProcessAggregatorChanges(changes, fromEndpoint: true);
    }

    private void OnWatcherFaulted(object? sender, string message)
    {
        CancellationTokenSource? loopCts = null;
        var sessions = new List<IGattBatterySession>();
        var ctsList = new List<CancellationTokenSource>();
        bool faultedNow = false;
        bool hadDevices = false;

        lock (gate)
        {
            if (!running) return;
            lastError = message;
            if (!watcher.IsRunning)
            {
                // 所有 watcher 都已停止：数据源进入 Faulted，取消在途探测并释放全部 GATT 会话。
                running = false;
                state = BluetoothDataSourceState.Faulted;
                faultedNow = true;
                loopCts = refreshLoopCts;
                refreshLoopCts = null;
                refreshLoopTask = null;
                foreach (var rt in runtimes.Values)
                {
                    rt.RefreshRequested = false;
                    if (rt.GattSession is { } session)
                    {
                        sessions.Add(session);
                        rt.GattSession = null;
                        rt.GattSessionEndpointId = null;
                    }

                    if (rt.SessionCts is { } cts)
                    {
                        ctsList.Add(cts);
                        rt.SessionCts = null;
                    }
                }

                runtimes.Clear();
                hadDevices = aggregator.GetSnapshot().Count > 0;
                aggregator.Clear();
            }
        }

        AddDiagnostic($"watcher fault: {message}");
        if (!faultedNow) return;

        UnhookWatcher();
        try { loopCts?.Cancel(); } catch { }
        foreach (var cts in ctsList)
        {
            try { cts.Cancel(); } catch { }
        }

        foreach (var session in sessions)
        {
            try { session.Dispose(); } catch { }
        }

        if (hadDevices) RaiseSnapshot();
        RaiseStateChanged();
    }

    // ==================== Change processing ====================

    private void ProcessAggregatorChanges(IReadOnlyList<BluetoothDeviceChange> changes, bool fromEndpoint)
    {
        if (changes.Count == 0) return;

        var publishes = new List<PublishItem>(changes.Count);
        var sessionsToDispose = new List<IGattBatterySession>();
        var ctsToCancel = new List<CancellationTokenSource>();
        var clearBatteryIds = new List<string>();

        lock (gate)
        {
            foreach (var change in changes)
            {
                var deviceId = change.DeviceId;

                if (change.DeviceStateChanged)
                    publishes.Add(CapturePublishLocked(change));

                if (change.Kind == BluetoothDeviceChangeKind.Removed || change.BecameDisconnected)
                {
                    // 断开/移除：取消该设备所有在途探测，立即释放 GATT 通知订阅，避免对已断开设备做任何读取。
                    // 注意：保留 runtime 对象（不 Remove），让同一设备的单飞 worker 在重连后继续复用，
                    // 避免旧 worker 退出时误清新 worker 的标志位。
                    if (runtimes.TryGetValue(deviceId, out var rt))
                    {
                        if (rt.GattSession is { } session)
                        {
                            sessionsToDispose.Add(session);
                            rt.GattSession = null;
                            rt.GattSessionEndpointId = null;
                        }

                        if (rt.SessionCts is { } cts)
                        {
                            ctsToCancel.Add(cts);
                            rt.SessionCts = null;
                        }

                        rt.RefreshRequested = false;
                        rt.ForceNextGatt = false;
                        rt.NextGattAttemptUtc = DateTimeOffset.MinValue;
                        rt.ActiveProbeBleEndpointId = null;
                    }

                    if (!options.KeepLastBatteryOnDisconnect
                        && change.Kind != BluetoothDeviceChangeKind.Removed
                        && change.Device is { BatteryLevel: not null })
                    {
                        clearBatteryIds.Add(deviceId);
                    }

                    continue;
                }

                if (!running || !fromEndpoint || change.Device is not { IsConnected: true })
                    continue;

                var runtime = GetOrCreateRuntimeLocked(deviceId);

                var connectedBleIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var ep in aggregator.GetEndpoints(deviceId))
                {
                    if (ep.IsConnected == true && ep.Transport.HasFlag(BluetoothTransport.LowEnergy))
                        connectedBleIds.Add(ep.Id);
                }

                // 只有 BLE 端点仍处于连接状态时才保留 Notify 会话；否则立刻释放。
                if (runtime.GattSession is not null
                    && (runtime.GattSessionEndpointId is null || !connectedBleIds.Contains(runtime.GattSessionEndpointId)))
                {
                    sessionsToDispose.Add(runtime.GattSession);
                    runtime.GattSession = null;
                    runtime.GattSessionEndpointId = null;
                }

                // 正在对该 BLE 端点做 GATT 探测时端点断开（即使经典端点仍在线）：立刻取消在途 GATT 操作。
                if (runtime.ActiveProbeBleEndpointId is not null
                    && !connectedBleIds.Contains(runtime.ActiveProbeBleEndpointId))
                {
                    if (runtime.SessionCts is { } probeCts)
                    {
                        ctsToCancel.Add(probeCts);
                        runtime.SessionCts = null;
                    }

                    runtime.ActiveProbeBleEndpointId = null;
                }

                runtime.SessionCts ??= new CancellationTokenSource();
                RequestBatteryRefreshLocked(deviceId, force: false);
            }
        }

        foreach (var cts in ctsToCancel)
        {
            try { cts.Cancel(); } catch { }
        }

        foreach (var session in sessionsToDispose)
        {
            try { session.Dispose(); } catch { }
        }

        foreach (var item in publishes)
            RaiseOrdered(item.Version, item.Args);

        foreach (var id in clearBatteryIds)
            ApplyBatteryLevel(id, null, BluetoothBatterySource.None, requireConnected: false);
    }

    private void ApplyBatteryLevel(string deviceId, int? level, BluetoothBatterySource source, bool requireConnected)
    {
        IReadOnlyList<BluetoothDeviceChange> changes;
        lock (gate)
        {
            if (!running) return;
            if (requireConnected)
            {
                if (!aggregator.TryGetDevice(deviceId, out var device) || !device.IsConnected) return;
            }

            changes = aggregator.ApplyBattery(deviceId, level, source);
        }

        ProcessAggregatorChanges(changes, fromEndpoint: false);
    }

    // ==================== Battery probing ====================

    private DeviceRuntime GetOrCreateRuntimeLocked(string deviceId)
    {
        if (!runtimes.TryGetValue(deviceId, out var runtime))
        {
            runtime = new DeviceRuntime();
            runtimes.Add(deviceId, runtime);
        }

        return runtime;
    }

    /// <summary>请求对某设备做一次电量探测（单飞 + 合并；调用方需持有 gate）。</summary>
    private bool RequestBatteryRefreshLocked(string deviceId, bool force)
    {
        if (!running) return false;

        var runtime = GetOrCreateRuntimeLocked(deviceId);
        if (force) runtime.ForceNextGatt = true;
        runtime.RefreshRequested = true;
        if (runtime.WorkerRunning) return false;

        runtime.WorkerRunning = true;
        runtime.WorkerTask = Task.Run(() => RefreshWorkerAsync(deviceId));
        return true;
    }

    private async Task RefreshWorkerAsync(string deviceId)
    {
        while (true)
        {
            CancellationToken token;
            lock (gate)
            {
                if (!running || !runtimes.TryGetValue(deviceId, out var runtime) || !runtime.RefreshRequested)
                {
                    if (runtimes.TryGetValue(deviceId, out var exiting))
                    {
                        exiting.WorkerRunning = false;
                        exiting.WorkerTask = null;
                    }

                    return;
                }

                runtime.RefreshRequested = false;
                if (!aggregator.TryGetDevice(deviceId, out var device) || !device.IsConnected)
                {
                    runtime.WorkerRunning = false;
                    runtime.WorkerTask = null;
                    return;
                }

                runtime.SessionCts ??= new CancellationTokenSource();
                token = runtime.SessionCts.Token;
            }

            try
            {
                await ProbeDeviceAsync(deviceId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 设备断开 / 停止：本轮结果作废。
            }
            catch (Exception ex)
            {
                AddDiagnostic($"battery probe failed for {deviceId}: {Describe(ex)}");
            }
        }
    }

    private async Task ProbeDeviceAsync(string deviceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        BluetoothDeviceInfo device;
        IReadOnlyList<BluetoothEndpoint> endpoints;
        lock (gate)
        {
            if (!running) return;
            if (!aggregator.TryGetDevice(deviceId, out var current) || !current.IsConnected) return;
            device = current;
            endpoints = aggregator.GetEndpoints(deviceId);
        }

        // ---------- 第一优先级：PnP 属性 DEVPKEY_Device_BatteryLevel ----------
        int? pnpLevel = null;
        string? pnpError = null;
        try
        {
            pnpLevel = await pnpProbe.TryReadAsync(deviceId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            pnpError = Describe(ex);
        }

        ct.ThrowIfCancellationRequested();

        if (pnpLevel is int level)
        {
            DropGattSession(deviceId, "PnP battery available");
            ApplyBatteryLevel(deviceId, level, BluetoothBatterySource.Pnp, requireConnected: true);
            AddDiagnostic($"PnP battery {level}% for {device.Name} ({deviceId})");
            return;
        }

        if (pnpError is not null)
            AddDiagnostic($"PnP battery read failed for {device.Name} ({deviceId}): {pnpError}");

        // ---------- 第二优先级：BLE GATT 直连（仅当 BLE 端点已确认连接） ----------
        if (!options.EnableGattFallback) return;

        BluetoothEndpoint? bleEndpoint = null;
        foreach (var candidate in endpoints)
        {
            if (candidate.IsConnected != true) continue;
            if (!candidate.Transport.HasFlag(BluetoothTransport.LowEnergy)) continue;
            if (bleEndpoint is null || string.CompareOrdinal(candidate.Id, bleEndpoint.Id) < 0)
                bleEndpoint = candidate;
        }

        if (bleEndpoint is null)
        {
            // 关键防坑：未确认 BLE 连接时绝不调用 FromIdAsync（尤其禁止 Uncached 强行读取）。
            return;
        }

        bool skip;
        lock (gate)
        {
            if (!running || !runtimes.TryGetValue(deviceId, out var runtime)) return;
            skip = runtime.GattSession is not null
                   || (!runtime.ForceNextGatt
                       && options.GattRetryDelay > TimeSpan.Zero
                       && timeProvider.GetUtcNow() < runtime.NextGattAttemptUtc);
            runtime.ForceNextGatt = false;
            if (!skip) runtime.ActiveProbeBleEndpointId = bleEndpoint.Id;
        }

        if (skip) return;

        ct.ThrowIfCancellationRequested();

        // 闭包按引用捕获 session：TryOpenAsync 返回后才会有 Notify 回调，此时 session 已赋值。
        IGattBatterySession? session = null;
        try
        {
            session = await gattProbe
                .TryOpenAsync(bleEndpoint.Id, level => OnGattNotification(deviceId, session, level), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AddDiagnostic($"GATT battery open failed for {device.Name} ({deviceId}): {Describe(ex)}");
            session = null;
        }
        finally
        {
            lock (gate)
            {
                if (runtimes.TryGetValue(deviceId, out var probeRuntime)
                    && string.Equals(probeRuntime.ActiveProbeBleEndpointId, bleEndpoint.Id, StringComparison.Ordinal))
                {
                    probeRuntime.ActiveProbeBleEndpointId = null;
                }
            }
        }

        if (session is null)
        {
            MarkGattAttempt(deviceId);
            return;
        }

        if (ct.IsCancellationRequested)
        {
            session.Dispose();
            ct.ThrowIfCancellationRequested();
        }

        var notifySubscribed = session.NotifySubscribed;
        var error = session.Error;
        var initialLevel = session.InitialLevel;

        var keepSession = false;
        lock (gate)
        {
            if (running
                && aggregator.TryGetDevice(deviceId, out var currentDevice)
                && currentDevice.IsConnected
                && runtimes.TryGetValue(deviceId, out var runtime)
                && runtime.GattSession is null
                && notifySubscribed)
            {
                runtime.GattSession = session;
                runtime.GattSessionEndpointId = bleEndpoint.Id;
                runtime.NextGattAttemptUtc = DateTimeOffset.MinValue;
                keepSession = true;
            }
        }

        if (initialLevel is int gattLevel)
            ApplyBatteryLevel(deviceId, gattLevel, BluetoothBatterySource.GattRead, requireConnected: true);

        if (error is not null)
            AddDiagnostic($"GATT battery unavailable for {device.Name} ({deviceId}): {error}");

        if (keepSession)
        {
            AddDiagnostic($"GATT notify subscribed for {device.Name} ({deviceId})");
        }
        else
        {
            try { session.Dispose(); } catch { }
            if (!notifySubscribed) MarkGattAttempt(deviceId);
        }
    }

    private void OnGattNotification(string deviceId, IGattBatterySession? session, int level)
    {
        if (session is null || level is < 0 or > 100) return;

        bool accepted;
        lock (gate)
        {
            accepted = running
                       && runtimes.TryGetValue(deviceId, out var runtime)
                       && ReferenceEquals(runtime.GattSession, session);
        }

        if (!accepted) return;

        ApplyBatteryLevel(deviceId, level, BluetoothBatterySource.GattNotify, requireConnected: true);
        AddDiagnostic($"GATT notify {level}% for {deviceId}");
    }

    private void DropGattSession(string deviceId, string reason)
    {
        IGattBatterySession? session = null;
        lock (gate)
        {
            if (runtimes.TryGetValue(deviceId, out var runtime) && runtime.GattSession is not null)
            {
                session = runtime.GattSession;
                runtime.GattSession = null;
                runtime.GattSessionEndpointId = null;
            }
        }

        if (session is null) return;
        try { session.Dispose(); } catch { }
        AddDiagnostic($"GATT session released for {deviceId}: {reason}");
    }

    private void MarkGattAttempt(string deviceId)
    {
        if (options.GattRetryDelay <= TimeSpan.Zero) return;
        lock (gate)
        {
            if (runtimes.TryGetValue(deviceId, out var runtime))
                runtime.NextGattAttemptUtc = timeProvider.GetUtcNow() + options.GattRetryDelay;
        }
    }

    private async Task RefreshLoopAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(options.BatteryRefreshInterval, timeProvider);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                IReadOnlyList<BluetoothDeviceInfo> snapshot;
                lock (gate)
                {
                    if (!running) return;
                    snapshot = aggregator.GetSnapshot();
                }

                foreach (var device in snapshot)
                {
                    if (!device.IsConnected) continue;
                    lock (gate)
                    {
                        if (!running) return;
                        RequestBatteryRefreshLocked(device.Id, force: false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AddDiagnostic($"refresh loop stopped: {Describe(ex)}");
        }
    }

    // ==================== Event publishing ====================

    /// <summary>在持有 gate 时生成事件参数：版本号与快照在同一临界区内捕获，保证一致。</summary>
    private PublishItem CapturePublishLocked(BluetoothDeviceChange change)
    {
        var version = ++versionCounter;
        var now = timeProvider.GetUtcNow();
        var snapshot = aggregator.GetSnapshot();
        var args = new BluetoothDevicesChangedEventArgs(version, change.Kind, change.DeviceId, change.Device, snapshot, now);
        return new PublishItem(version, args);
    }

    private void RaiseSnapshot()
    {
        long version;
        DateTimeOffset now;
        lock (gate)
        {
            version = ++versionCounter;
            now = timeProvider.GetUtcNow();
        }

        var args = new BluetoothDevicesChangedEventArgs(
            version,
            BluetoothDeviceChangeKind.Snapshot,
            deviceId: null,
            device: null,
            devices: Array.Empty<BluetoothDeviceInfo>(),
            timestamp: now);
        RaiseOrdered(version, args);
    }

    private void RaiseOrdered(long version, BluetoothDevicesChangedEventArgs args)
    {
        var context = options.EventSynchronizationContext;
        lock (raiseGate)
        {
            if (version <= lastRaisedVersion) return;
            lastRaisedVersion = version;

            var handler = DevicesChanged;
            if (handler is null) return;

            if (context is not null)
            {
                context.Post(
                    state =>
                    {
                        var (h, a) = ((EventHandler<BluetoothDevicesChangedEventArgs>, BluetoothDevicesChangedEventArgs))state!;
                        InvokeDevicesChanged(h, a);
                    },
                    (handler, args));
            }
            else
            {
                InvokeDevicesChanged(handler, args);
            }
        }
    }

    private void InvokeDevicesChanged(EventHandler<BluetoothDevicesChangedEventArgs> handler, BluetoothDevicesChangedEventArgs args)
    {
        try
        {
            handler(this, args);
        }
        catch
        {
            // 消费方异常不能影响 watcher 回调线程与数据源状态。
        }
    }

    private void RaiseStateChanged()
    {
        EventHandler<BluetoothDataSourceStateChangedEventArgs>? handler;
        BluetoothDataSourceStateChangedEventArgs args;
        lock (gate)
        {
            handler = StateChanged;
            args = new BluetoothDataSourceStateChangedEventArgs(state, lastError, timeProvider.GetUtcNow());
        }

        if (handler is null) return;

        var context = options.EventSynchronizationContext;
        if (context is not null)
        {
            context.Post(
                state =>
                {
                    var (h, a) = ((EventHandler<BluetoothDataSourceStateChangedEventArgs>, BluetoothDataSourceStateChangedEventArgs))state!;
                    InvokeStateChanged(h, a);
                },
                (handler, args));
        }
        else
        {
            InvokeStateChanged(handler, args);
        }
    }

    private void InvokeStateChanged(EventHandler<BluetoothDataSourceStateChangedEventArgs> handler, BluetoothDataSourceStateChangedEventArgs args)
    {
        try
        {
            handler(this, args);
        }
        catch
        {
        }
    }

    // ==================== Diagnostics ====================

    private void AddDiagnostic(string message)
    {
        var line = $"{timeProvider.GetUtcNow().ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {message}";
        lock (gate)
        {
            diagnostics.Enqueue(line);
            while (diagnostics.Count > MaxDiagnosticLines) diagnostics.Dequeue();
        }

        var handler = DiagnosticLogged;
        if (handler is null) return;
        try { handler(this, line); } catch { }
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";
}
