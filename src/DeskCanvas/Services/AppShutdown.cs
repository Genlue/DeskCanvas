using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace DeskCanvas.Services;

/// <summary>
/// The one place that asks the application to exit.
/// <para>
/// The settings window is a reusable singleton that hides instead of closing (a closed Avalonia
/// window can never be shown again), so every real exit has to be announced here first —
/// <see cref="Views.Settings"/> lets its close through only while <see cref="IsShuttingDown"/> is
/// set, and otherwise merely hides itself.
/// </para>
/// </summary>
public static class AppShutdown
{
    /// <summary>True once an exit has been requested; windows may really close from now on.</summary>
    public static bool IsShuttingDown { get; private set; }

    /// <summary>Close every window and terminate the application.</summary>
    public static void Request()
    {
        IsShuttingDown = true;

        // The maintenance timer must not fire while the windows are being torn down: it would
        // schedule a compacting collection onto the thread pool in the middle of teardown, for a
        // process that is about to exit.
        MemoryTrimmerService.StopPeriodicRelease();

        // 先清理所有由宿主拉起的 GlassShell 与 8 个独立原生应用壳进程。
        try
        {
            if (App.Services?.GetService(typeof(IGlassUiShellService)) is GlassUiBridgeService glassBridge)
                glassBridge.TerminateAllShells();
        }
        catch { }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();

        // 兜底：若某个隐藏窗口或后台线程阻止消息循环退出，短延迟后强制结束进程。
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(600);
            System.Environment.Exit(0);
        });
    }
}
