using System.Diagnostics;

namespace DeskCanvas.DataSources.Harness;

internal sealed class FakeEndpointWatcher : IBluetoothEndpointWatcher
{
    public event EventHandler<BluetoothEndpoint>? EndpointAdded;

    public event EventHandler<BluetoothEndpoint>? EndpointUpdated;

    public event EventHandler<string>? EndpointRemoved;

    public event EventHandler<string>? WatcherFaulted;

    public bool IsRunning { get; private set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public int DisposeCount { get; private set; }

    public Exception? StartException { get; set; }

    public bool RunOnStart { get; set; } = true;

    public void Start()
    {
        StartCount++;
        if (StartException is not null) throw StartException;
        IsRunning = RunOnStart;
    }

    public void Stop()
    {
        StopCount++;
        IsRunning = false;
    }

    public void Dispose()
    {
        DisposeCount++;
        IsRunning = false;
    }

    public void RaiseAdded(BluetoothEndpoint endpoint) => EndpointAdded?.Invoke(this, endpoint);

    public void RaiseUpdated(BluetoothEndpoint endpoint) => EndpointUpdated?.Invoke(this, endpoint);

    public void RaiseRemoved(string endpointId) => EndpointRemoved?.Invoke(this, endpointId);

    public void RaiseFault(string message, bool stillRunning = false)
    {
        IsRunning = stillRunning;
        WatcherFaulted?.Invoke(this, message);
    }
}

internal sealed class FakePnpBatteryProbe : IPnpBatteryProbe
{
    private readonly object sync = new();
    private readonly List<string> calls = new();
    private Func<string, CancellationToken, Task<int?>> handler;

    public FakePnpBatteryProbe(Func<string, CancellationToken, Task<int?>>? handler = null)
    {
        this.handler = handler ?? ((_, _) => Task.FromResult<int?>(null));
    }

    public int Calls
    {
        get { lock (sync) return calls.Count; }
    }

    public IReadOnlyList<string> CallIds
    {
        get { lock (sync) return calls.ToArray(); }
    }

    public Func<string, CancellationToken, Task<int?>> Handler
    {
        get { lock (sync) return handler; }
        set { lock (sync) handler = value; }
    }

    public Task<int?> TryReadAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        Func<string, CancellationToken, Task<int?>> current;
        lock (sync)
        {
            calls.Add(deviceId);
            current = handler;
        }

        return current(deviceId, cancellationToken);
    }
}

internal sealed class FakeGattBatteryProbe : IGattBatteryProbe
{
    private readonly object sync = new();
    private readonly List<string> calls = new();
    private Func<string, Action<int>, CancellationToken, Task<IGattBatterySession>> handler;

    public FakeGattBatteryProbe(Func<string, Action<int>, CancellationToken, Task<IGattBatterySession>>? handler = null)
    {
        this.handler = handler ?? ((id, _, _) => Task.FromResult<IGattBatterySession>(new FakeGattSession
        {
            InitialLevel = 50,
            NotifySubscribed = true,
            DeviceId = id,
        }));
    }

    public int Calls
    {
        get { lock (sync) return calls.Count; }
    }

    public IReadOnlyList<string> CallIds
    {
        get { lock (sync) return calls.ToArray(); }
    }

    public Func<string, Action<int>, CancellationToken, Task<IGattBatterySession>> Handler
    {
        get { lock (sync) return handler; }
        set { lock (sync) handler = value; }
    }

    public Task<IGattBatterySession> TryOpenAsync(string bleDeviceId, Action<int> onBatteryLevel, CancellationToken cancellationToken)
    {
        Func<string, Action<int>, CancellationToken, Task<IGattBatterySession>> current;
        lock (sync)
        {
            calls.Add(bleDeviceId);
            current = handler;
        }

        return current(bleDeviceId, onBatteryLevel, cancellationToken);
    }
}

internal sealed class FakeGattSession : IGattBatterySession
{
    public string? DeviceId { get; set; }

    public int? InitialLevel { get; set; }

    public bool NotifySubscribed { get; set; }

    public string? Error { get; set; }

    public int DisposeCount;

    public Action<int>? Callback { get; set; }

    public bool Disposed => Volatile.Read(ref DisposeCount) > 0;

    public void Emit(int level) => Callback?.Invoke(level);

    public void Dispose()
    {
        Interlocked.Increment(ref DisposeCount);
    }
}

/// <summary>记录 Post 次数并在 Post 执行期间把 Current 设置为自身（模拟 UI 同步上下文）。</summary>
internal sealed class CountingSynchronizationContext : SynchronizationContext
{
    private int posts;

    public int Posts => Volatile.Read(ref posts);

    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref posts);
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            d(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}

internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void False(bool condition, string message)
    {
        if (condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message}（期望 {Format(expected)}，实际 {Format(actual)}）");
    }

    public static void NotNull(object? value, string message)
    {
        if (value is null) throw new InvalidOperationException(message);
    }

    public static void Contains(string expectedPart, string? actual, string message)
    {
        if (actual is null || !actual.Contains(expectedPart, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{message}（期望包含 \"{expectedPart}\"，实际 \"{actual}\"）");
    }

    private static string Format<T>(T value) => value is null ? "null" : value.ToString() ?? string.Empty;
}

internal static class WaitHelper
{
    public static async Task UntilAsync(Func<bool> condition, string message, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return;
            await Task.Delay(10).ConfigureAwait(false);
        }

        if (condition()) return;
        throw new TimeoutException($"{message}（等待 {timeoutMs} ms 超时）");
    }
}
