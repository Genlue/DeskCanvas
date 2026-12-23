using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Attributes;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Locales;
using GridSettings = DeskCanvas.Core.Models.Settings.Grid;
using SettingsWindow = DeskCanvas.Views.Settings;

namespace DeskCanvas.Services;

/// <summary>
/// Named Pipe JSON-RPC bridge between the .NET/Avalonia DeskCanvas widget host and the
/// standalone GlassDesign (Tauri 2 + Leptos 0.8) non-widget UI shell.
/// </summary>
public sealed partial class GlassUiBridgeService : IGlassUiShellService
{
    public const string PipeName = "DeskCanvas.GlassUi.v1";

    private static readonly string[] GalleryCategoryOrder =
    [
        "WidgetCategory_macOS",
        "WidgetCategory_ClockCalendar",
        "WidgetCategory_Weather",
        "WidgetCategory_SystemStatus",
        "WidgetCategory_Productivity",
        "WidgetCategory_Launcher",
        "WidgetCategory_Lifestyle",
        "WidgetCategory_Utilities",
        "WidgetCategory_Container",
    ];

    private static readonly (int Columns, int Rows, string ShortLabel, string FullLabel)[] DiscreteMacOsSpans =
    [
        (4, 1, "搜索条", "搜索条 (4×1)"),
        (2, 2, "小", "小 (2×2)"),
        (4, 2, "中", "中 (4×2)"),
        (4, 4, "大", "大 (4×4)"),
        (8, 4, "超大横排", "超大横排 (8×4)"),
        (4, 8, "超大竖排", "超大竖排 (4×8)"),
    ];

    private static string FormatDiscreteSpanLabel(int columns, int rows)
    {
        foreach (var (c, r, _, full) in DiscreteMacOsSpans)
        {
            if (c == columns && r == rows) return full;
        }
        return $"{columns}×{rows}";
    }

    private bool IsFreeformSpanWidget(WidgetLayout widget, Views.Widget? liveWindow)
    {
        if (liveWindow?.Content != null)
            return liveWindow.Content is not DeskCanvas.Core.Interfaces.IFixedSizeWidget;

        try
        {
            var assembly = assemblyProvider.LoadAssembly(widget.Type);
            var sub = (widget.SubType ?? string.Empty).Trim();
            var attr = assembly.GetCustomAttributes<WidgetInfoAttribute>()
                .FirstOrDefault(a =>
                    string.Equals(a.ViewType.Name, sub, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(a.LegacySubTypes)
                        && a.LegacySubTypes.Split(',').Any(l => string.Equals(l.Trim(), sub, StringComparison.OrdinalIgnoreCase))));
            if (attr != null)
                return !typeof(DeskCanvas.Core.Interfaces.IFixedSizeWidget).IsAssignableFrom(attr.ViewType);
        }
        catch
        {
            // Fall through to non-freeform default.
        }

        return false;
    }

    private IReadOnlyList<(int Columns, int Rows, string Label)> ResolveAllowedDiscreteSpans(WidgetLayout widget, Views.Widget? liveWindow)
    {
        if (IsFreeformSpanWidget(widget, liveWindow))
            return [];

        var supported = new HashSet<(int, int)>();

        if (liveWindow?.Content is DeskCanvas.Core.Interfaces.IFixedSizeWidget fixedWidget)
        {
            foreach (var s in fixedWidget.PresetSpans) supported.Add(s);
            foreach (var s in fixedWidget.AllowedBaseSpans) supported.Add(s);
        }
        else
        {
            try
            {
                var assembly = assemblyProvider.LoadAssembly(widget.Type);
                var sub = (widget.SubType ?? string.Empty).Trim();
                var attr = assembly.GetCustomAttributes<WidgetInfoAttribute>()
                    .FirstOrDefault(a =>
                        string.Equals(a.ViewType.Name, sub, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrWhiteSpace(a.LegacySubTypes)
                            && a.LegacySubTypes.Split(',').Any(l => string.Equals(l.Trim(), sub, StringComparison.OrdinalIgnoreCase))));
                if (attr != null)
                {
                    if (attr.PresetSpans.Count > 0)
                    {
                        foreach (var s in attr.PresetSpans) supported.Add(s);
                    }
                    else
                    {
                        supported.Add((attr.DefaultColumns, attr.DefaultRows));
                    }
                }
            }
            catch
            {
                // Fallback below.
            }
        }

        var result = new List<(int Columns, int Rows, string Label)>();
        foreach (var (c, r, shortLabel, _) in DiscreteMacOsSpans)
        {
            if (supported.Contains((c, r)))
                result.Add((c, r, shortLabel));
        }

        if (result.Count == 0)
        {
            // Legacy widgets without matching macOS preset spans fall back to S/M/L discrete presets.
            result.Add((2, 2, "小"));
            result.Add((4, 2, "中"));
            result.Add((4, 4, "大"));
        }

        return result;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private readonly IAppSettingsProvider appSettingsProvider;
    private readonly ILayoutProvider layoutProvider;
    private readonly IThemeService themeService;
    private readonly ILocaleService localeService;
    private readonly IAssemblyProvider assemblyProvider;
    private readonly DisplayMonitorService displayMonitor;
    private readonly WidgetFactory widgetFactory;
    private readonly ProfileService profileService;
    private readonly UpdateService updateService;
    private readonly Func<SettingsWindow> legacySettingsFallback;
    private readonly NativeAppsService nativeApps = new();
    private readonly object shellProcessesLock = new();
    private readonly Dictionary<string, Process> runningShells = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? cts;
    private Task? listenerTask;
    private bool disposed;

    public GlassUiBridgeService(
        IAppSettingsProvider appSettingsProvider,
        ILayoutProvider layoutProvider,
        IThemeService themeService,
        ILocaleService localeService,
        IAssemblyProvider assemblyProvider,
        DisplayMonitorService displayMonitor,
        WidgetFactory widgetFactory,
        ProfileService profileService,
        UpdateService updateService,
        Func<SettingsWindow> legacySettingsFallback)
    {
        this.appSettingsProvider = appSettingsProvider;
        this.layoutProvider = layoutProvider;
        this.themeService = themeService;
        this.localeService = localeService;
        this.assemblyProvider = assemblyProvider;
        this.displayMonitor = displayMonitor;
        this.widgetFactory = widgetFactory;
        this.profileService = profileService;
        this.updateService = updateService;
        this.legacySettingsFallback = legacySettingsFallback;
    }

    private const int PipeListenerCount = 8;

    public void Start()
    {
        if (listenerTask != null || disposed) return;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        listenerTask = Task.WhenAll(
            Enumerable.Range(0, PipeListenerCount)
                .Select(_ => Task.Run(() => ListenLoopAsync(ct), ct)));
    }

    private readonly HashSet<int> launchedPids = [];

    public void OpenAppSettings(string? initialPage = null)
    {
        var args = string.IsNullOrWhiteSpace(initialPage)
            ? "--mode settings"
            : $"--mode settings --page {Uri.EscapeDataString(initialPage)}";

        if (!TryLaunchShell(args, singleInstanceKey: "settings"))
        {
            GlassDiagnostics.Event("[glass-shell] failed to launch deskcanvas-glass-shell.exe for settings (legacy Avalonia settings fallback disabled)");
        }
    }

    public void OpenOnboarding(bool migrated = false)
    {
        var args = migrated
            ? "--mode onboarding --page migrated"
            : "--mode onboarding";

        if (!TryLaunchShell(args, singleInstanceKey: "onboarding"))
        {
            GlassDiagnostics.Event("[glass-shell] failed to launch deskcanvas-glass-shell.exe for onboarding");
        }
    }

    public bool TryOpenWidgetSettings(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return false;
        return TryLaunchShell(
            $"--mode widget-settings --instance {Uri.EscapeDataString(instanceId)}",
            singleInstanceKey: $"widget-settings:{instanceId}");
    }

    public bool TryOpenWidgetContextMenu(string instanceId, double screenX, double screenY)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return false;
        return TryLaunchShell(
            $"--mode context-menu --target widget --instance {Uri.EscapeDataString(instanceId)} --x {(int)Math.Round(screenX)} --y {(int)Math.Round(screenY)}",
            singleInstanceKey: null);
    }

    public bool TryOpenTrayContextMenu(double screenX, double screenY)
    {
        return TryLaunchShell(
            $"--mode context-menu --target tray --x {(int)Math.Round(screenX)} --y {(int)Math.Round(screenY)}",
            singleInstanceKey: null);
    }

    public bool TryOpenNativeApp(string appId)
    {
        if (string.Equals(appId, "windowscalc", StringComparison.OrdinalIgnoreCase)
            || string.Equals(appId, "calc", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
                return true;
            }
            catch
            {
                try
                {
                    Process.Start(new ProcessStartInfo("ms-calculator:") { UseShellExecute = true });
                    return true;
                }
                catch { return false; }
            }
        }

        if (!NativeAppCatalog.TryGet(appId, out var app))
            return false;
        var dedicatedExe = NativeAppCatalog.FindExecutable(app);
        return TryLaunchShell(
            $"--mode native-app --page {app.Id}",
            singleInstanceKey: $"native-app:{app.Id}",
            explicitExePath: dedicatedExe);
    }

    private static string? FindShellExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "DeskCanvas.GlassShell.exe"),
            Path.Combine(baseDir, "deskcanvas-glass-shell.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "DeskCanvas.GlassShell", "target", "release", "deskcanvas-glass-shell.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "DeskCanvas.GlassShell", "target", "debug", "deskcanvas-glass-shell.exe"),
        };

        foreach (var path in candidates)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (File.Exists(full)) return full;
            }
            catch
            {
                // Ignore invalid probe paths.
            }
        }

        return null;
    }

    private bool TryLaunchShell(string arguments, string? singleInstanceKey, string? explicitExePath = null)
    {
        if (!string.IsNullOrWhiteSpace(singleInstanceKey))
        {
            lock (shellProcessesLock)
            {
                if (runningShells.TryGetValue(singleInstanceKey, out var existing))
                {
                    var alive = false;
                    try { alive = !existing.HasExited; } catch { alive = false; }

                    if (alive)
                    {
                        if (TryFocusProcessWindow(existing)) return true;
                        // The process is alive but no window of it can be restored (e.g. its
                        // window is gone): drop the stale entry and launch a fresh shell below
                        // instead of silently swallowing the click.
                        try { existing.Dispose(); } catch { }
                        runningShells.Remove(singleInstanceKey);
                    }

                    try { existing.Dispose(); } catch { }
                    runningShells.Remove(singleInstanceKey);
                }
            }
        }

        var exe = !string.IsNullOrWhiteSpace(explicitExePath) && File.Exists(explicitExePath)
            ? explicitExePath
            : FindShellExecutable();
        if (exe == null) return false;

        try
        {
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            });
            if (proc == null) return false;

            lock (shellProcessesLock)
            {
                launchedPids.Add(proc.Id);
                if (!string.IsNullOrWhiteSpace(singleInstanceKey))
                {
                    runningShells[singleInstanceKey] = proc;
                }
                else
                {
                    // Prune exited entries when launching transient menus.
                    var deadKeys = new List<string>();
                    foreach (var kv in runningShells)
                    {
                        var dead = false;
                        try { dead = kv.Value.HasExited; } catch { dead = true; }
                        if (dead)
                        {
                            try { kv.Value.Dispose(); } catch { }
                            deadKeys.Add(kv.Key);
                        }
                    }
                    foreach (var k in deadKeys) runningShells.Remove(k);
                    proc.Dispose();
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private const int SwShow = 5;
    private const int SwRestore = 9;
    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly IntPtr HwndNotTopMost = new(-2);
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpShowWindow = 0x0040;
    private const uint GwOwner = 4;

    /// <summary>
    /// Surface the main window of an already-running shell process (settings, widget settings,
    /// onboarding ...). Returns false when the process has no restorable window left, so the
    /// caller can drop the stale entry and launch a fresh shell.
    /// <para>
    /// The previous implementation called <c>ShowWindow(SW_RESTORE)</c> and
    /// <c>SetForegroundWindow</c> straight from the host process. When the settings window was
    /// minimized that restored it in the background at best: the host is not the foreground
    /// process, so Windows silently refused <c>SetForegroundWindow</c> — from the user's side
    /// the "软件设置" menu click did nothing at all. It also depended on
    /// <see cref="Process.MainWindowHandle"/> alone, which misses a hidden/owned window. Here
    /// the window is located by enumerating all top-level windows of the process, restored with
    /// SW_RESTORE, and actually raised by sharing the input state with the foreground/target
    /// threads before calling SetForegroundWindow (the standard Win32 foreground-lock bypass).
    /// </para>
    /// </summary>
    private static bool TryFocusProcessWindow(Process proc)
    {
        if (!OperatingSystem.IsWindows())
        {
            try { return !proc.HasExited; } catch { return false; }
        }

        try
        {
            proc.Refresh();
            uint pid = (uint)proc.Id;
            var target = proc.MainWindowHandle;
            if (!IsProcessTopLevelWindow(target, pid))
                target = FindProcessWindow(pid);
            if (target == IntPtr.Zero) return false;

            RestoreAndActivateWindow(target);
            return true;
        }
        catch
        {
            // Best-effort foreground activation.
            return false;
        }
    }

    private static bool IsProcessTopLevelWindow(IntPtr hWnd, uint pid) =>
        hWnd != IntPtr.Zero
        && IsWindow(hWnd)
        && GetWindowThreadProcessId(hWnd, out var windowPid) != 0
        && windowPid == pid;

    /// <summary>
    /// Pick the process's real top-level window: prefer a visible, unowned window with a
    /// title (the Tauri main window). Owned popups/tool windows are skipped; if none is visible
    /// a hidden unowned titled window is returned as a last resort so SW_SHOW can bring it back.
    /// </summary>
    private static IntPtr FindProcessWindow(uint pid)
    {
        IntPtr best = IntPtr.Zero;
        var bestScore = -1;
        EnumWindows((hWnd, _) =>
        {
            if (GetWindowThreadProcessId(hWnd, out var windowPid) == 0 || windowPid != pid) return true;
            if (GetWindow(hWnd, GwOwner) != IntPtr.Zero) return true;

            var visible = IsWindowVisible(hWnd);
            var titled = GetWindowTextLength(hWnd) > 0;
            var score = (visible ? 4 : 0) + (titled ? 2 : 0) + (IsIconic(hWnd) ? 0 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                best = hWnd;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static void RestoreAndActivateWindow(IntPtr target)
    {
        var wasMinimized = IsIconic(target);

        // Attach our input queue to the target's (and the current foreground window's) thread so
        // the foreground lock treats this background host like the foreground process.
        var foreground = GetForegroundWindow();
        var currentThread = GetCurrentThreadId();
        var targetThread = GetWindowThreadProcessId(target, out _);
        var foregroundThread = foreground != IntPtr.Zero
            ? GetWindowThreadProcessId(foreground, out _)
            : 0;

        var attachedToTarget = targetThread != 0 && targetThread != currentThread
            && AttachThreadInput(currentThread, targetThread, true);
        var attachedForegroundToTarget = foregroundThread != 0 && targetThread != 0
            && foregroundThread != targetThread
            && AttachThreadInput(foregroundThread, targetThread, true);
        try
        {
            ShowWindow(target, wasMinimized ? SwRestore : SwShow);

            // Brief topmost flip is the z-order part that SetForegroundWindow alone cannot
            // guarantee from a background process.
            SetWindowPos(target, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            SetWindowPos(target, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);

            BringWindowToTop(target);
            SetForegroundWindow(target);
            SetFocus(target);
            if (GetForegroundWindow() != target)
                SwitchToThisWindow(target, true);
        }
        finally
        {
            if (attachedForegroundToTarget)
                AttachThreadInput(foregroundThread, targetThread, false);
            if (attachedToTarget)
                AttachThreadInput(currentThread, targetThread, false);
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connectedPipe = pipe;
                pipe = null;
                _ = Task.Run(() => HandleClientAsync(connectedPipe, ct), ct);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            await using (pipe)
            using (var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
            await using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
            {
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var response = await DispatchJsonRpcAsync(line).ConfigureAwait(false);
                    await writer.WriteLineAsync(response).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Client disconnected abruptly (broken pipe).
        }
    }

    private async Task<string> DispatchJsonRpcAsync(string requestLine)
    {
        string? id = null;
        try
        {
            var root = JsonNode.Parse(requestLine)?.AsObject();
            id = root?["id"]?.ToString();
            var method = root?["method"]?.GetValue<string>() ?? string.Empty;
            var @params = root?["params"] as JsonObject;

            JsonNode? result = method switch
            {
                "host.ping" => new JsonObject
                {
                    ["ok"] = true,
                    ["version"] = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "5.0.0",
                },
                "onboarding.getState" => BuildOnboardingState(),
                "onboarding.complete" => await CompleteOnboardingAsync().ConfigureAwait(false),
                "onboarding.open" => OpenOnboardingRpc(@params),
                "settings.get" => BuildSettingsSnapshot(),
                "settings.patch" => await ApplySettingsPatchAsync(@params).ConfigureAwait(false),
                "gallery.list" => BuildGalleryCatalog(),
                "gallery.place" => await PlaceWidgetFromGalleryAsync(@params).ConfigureAwait(false),
                "screens.list" => await BuildScreensListAsync(refresh: false).ConfigureAwait(false),
                "screens.refresh" => await BuildScreensListAsync(refresh: true).ConfigureAwait(false),
                "screens.update" => await UpdateScreenConfigAsync(@params).ConfigureAwait(false),
                "screens.openGridEditor" => await OpenScreenGridEditorAsync(@params).ConfigureAwait(false),
                "screens.deleteDetached" => await DeleteDetachedScreenAsync(@params?["configId"]?.GetValue<string>()).ConfigureAwait(false),
                "widgets.list" => BuildWidgetsList(),
                "widgets.getSchema" => await BuildWidgetSchemaAsync(@params?["instanceId"]?.GetValue<string>()).ConfigureAwait(false),
                "widgets.updateSettings" => await UpdateWidgetSettingsAsync(@params).ConfigureAwait(false),
                "widgets.openNativeSettings" => await OpenNativeWidgetSettingsAsync(@params?["instanceId"]?.GetValue<string>()).ConfigureAwait(false),
                "widgets.action" => await ExecuteWidgetActionAsync(@params).ConfigureAwait(false),
                "widgets.resize" => await ResizeWidgetAsync(@params).ConfigureAwait(false),
                "widgets.remove" => await RemoveWidgetAsync(@params?["instanceId"]?.GetValue<string>()).ConfigureAwait(false),
                "widgets.moveToScreen" => await MoveWidgetToScreenAsync(@params).ConfigureAwait(false),
                "widgets.toggleHidden" => await ToggleWidgetsHiddenAsync().ConfigureAwait(false),
                "widgets.openEditor" => await OpenWidgetEditorFromShellAsync(@params?["instanceId"]?.GetValue<string>()).ConfigureAwait(false),
                "menu.getActions" => BuildMenuActions(
                    @params?["target"]?.GetValue<string>() ?? "widget",
                    @params?["instanceId"]?.GetValue<string>()),
                "menu.execute" => await ExecuteMenuActionAsync(@params).ConfigureAwait(false),
                "profiles.list" => BuildProfilesList(),
                "profiles.switch" => await SwitchProfileAsync(@params?["name"]?.GetValue<string>()).ConfigureAwait(false),
                "profiles.create" => await CreateProfileAsync(@params).ConfigureAwait(false),
                "profiles.duplicate" => await DuplicateProfileAsync(@params).ConfigureAwait(false),
                "profiles.rename" => await RenameProfileAsync(@params).ConfigureAwait(false),
                "profiles.delete" => await DeleteProfileAsync(@params?["name"]?.GetValue<string>()).ConfigureAwait(false),
                "appearance.openWallpaperAlign" => await OpenWallpaperAlignAsync().ConfigureAwait(false),
                "appearance.resetGlassFace" => await ResetGlassFaceAsync().ConfigureAwait(false),
                "appearance.resetLiquidGlass" => await ResetLiquidGlassAsync().ConfigureAwait(false),
                "appearance.refreshGlassWallpaper" => await RefreshGlassWallpaperAsync().ConfigureAwait(false),
                "system.openFolder" => OpenSystemFolder(@params?["kind"]?.GetValue<string>()),
                "system.pickFolder" => await PickFolderAsync(@params?["title"]?.GetValue<string>()),
                "system.pickImage" => await PickImageFileAsync(@params?["title"]?.GetValue<string>()),
                "system.pickFiles" => await PickFilesAsync(@params?["title"]?.GetValue<string>(), imagesOnly: false),
                "system.pickImages" => await PickFilesAsync(@params?["title"]?.GetValue<string>(), imagesOnly: true),
                "system.listImages" => ListImagesInFolder(@params?["folder"]?.GetValue<string>()),
                "system.openUrl" => OpenSystemUrl(@params?["url"]?.GetValue<string>()),
                "system.openNativeApp" => new JsonObject { ["ok"] = TryOpenNativeApp(@params?["app"]?.GetValue<string>() ?? string.Empty) },
                "system.runningProcesses" => GetRunningProcesses(),
                "system.fonts" => GetSystemFonts(),
                "system.timeZones" => GetSystemTimeZones(),
                "system.browsers" => GetSystemBrowsers(),
                "region.search" => await SearchRegionAsync(@params?["query"]?.GetValue<string>()).ConfigureAwait(false),
                "region.setDefault" => await SetDefaultRegionAsync(@params).ConfigureAwait(false),
                "region.clearDefault" => await ClearDefaultRegionAsync().ConfigureAwait(false),
                "update.check" => await CheckForUpdatesForShellAsync().ConfigureAwait(false),
                "update.getState" => BuildUpdateState(),
                "update.download" => StartUpdateDownload(),
                "update.cancel" => CancelUpdateDownload(),
                "update.install" => InstallUpdate(),
                "update.later" => LaterUpdate(),
                "update.skip" => SkipUpdate(),
                "update.openBrowser" => OpenUpdateInBrowser(),
                _ when nativeApps.CanHandle(method) => await nativeApps.HandleAsync(method, @params).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown IPC method: {method}"),
            };

            return new JsonObject
            {
                ["id"] = id,
                ["ok"] = true,
                ["result"] = result,
            }.ToJsonString(JsonOptions);
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["id"] = id,
                ["ok"] = false,
                ["error"] = ex.Message,
            }.ToJsonString(JsonOptions);
        }
    }

    private JsonObject BuildOnboardingState()
    {
        var completed = appSettingsProvider.Get().HasCompletedOnboarding || V4MigrationService.IsSentinelCompleted();
        var report = V4MigrationService.ReadReport();

        var migratedArr = new JsonArray();
        var skippedArr = new JsonArray();
        if (report != null)
        {
            foreach (var item in report.MigratedItems)
            {
                migratedArr.Add(new JsonObject
                {
                    ["instanceId"] = item.InstanceId,
                    ["oldType"] = item.OldType,
                    ["oldSubType"] = item.OldSubType,
                    ["newType"] = item.NewType,
                    ["newSubType"] = item.NewSubType,
                });
            }
            foreach (var item in report.SkippedItems)
            {
                skippedArr.Add(new JsonObject
                {
                    ["instanceId"] = item.InstanceId,
                    ["oldType"] = item.OldType,
                    ["oldSubType"] = item.OldSubType,
                    ["reason"] = item.Reason,
                });
            }
        }

        return new JsonObject
        {
            ["hasCompletedOnboarding"] = completed,
            ["isV4Upgrade"] = report?.IsV4Upgrade ?? false,
            ["migratedCount"] = report?.MigratedCount ?? 0,
            ["skippedCount"] = report?.SkippedCount ?? 0,
            ["backupPath"] = report?.BackupPath,
            ["migratedItems"] = migratedArr,
            ["skippedItems"] = skippedArr,
        };
    }

    private async Task<JsonNode> CompleteOnboardingAsync()
    {
        V4MigrationService.MarkSentinelCompleted();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var current = appSettingsProvider.Get();
            if (!current.HasCompletedOnboarding)
                appSettingsProvider.Save(current with { HasCompletedOnboarding = true });
        });
        return new JsonObject { ["ok"] = true };
    }

    private JsonObject OpenOnboardingRpc(JsonObject? @params)
    {
        var migrated = @params?["migrated"]?.GetValue<bool>() ?? false;
        OpenOnboarding(migrated);
        return new JsonObject { ["opened"] = true };
    }

    /// <summary>结束所有由 DeskCanvas 启动的 GlassShell 与独立原生应用壳进程。</summary>
    public void TerminateAllShells()
    {
        List<Process> toKill;
        int[] pidsToKill;
        lock (shellProcessesLock)
        {
            toKill = runningShells.Values.ToList();
            runningShells.Clear();
            pidsToKill = launchedPids.ToArray();
            launchedPids.Clear();
        }

        foreach (var proc in toKill)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        // Kill any transient child PIDs we spawned (menus/dialogs) without touching unrelated processes.
        foreach (var pid in pidsToKill)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited)
                    p.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
        TerminateAllShells();
        nativeApps.Dispose();
    }
}

internal static class JsonObjectExtensions
{
    public static JsonObject Also(this JsonObject obj, Action<JsonObject> mutate)
    {
        mutate(obj);
        return obj;
    }
}
