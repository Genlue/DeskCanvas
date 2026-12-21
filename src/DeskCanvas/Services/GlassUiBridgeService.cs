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
public sealed class GlassUiBridgeService : IGlassUiShellService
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
                var attr = assembly.GetCustomAttributes<WidgetInfoAttribute>()
                    .FirstOrDefault(a => string.Equals(a.ViewType.Name, widget.SubType, StringComparison.Ordinal));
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
        this.legacySettingsFallback = legacySettingsFallback;
    }

    public void Start()
    {
        if (listenerTask != null || disposed) return;
        cts = new CancellationTokenSource();
        listenerTask = Task.Run(() => ListenLoopAsync(cts.Token));
    }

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
        var normalized = (appId ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("notes" or "reminders" or "calendar" or "clock" or "schedule" or "weather" or "clipboard"))
            return false;
        return TryLaunchShell(
            $"--mode native-app --page {normalized}",
            singleInstanceKey: $"native-app:{normalized}");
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

    private bool TryLaunchShell(string arguments, string? singleInstanceKey)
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
                        TryFocusProcessWindow(existing);
                        return true;
                    }

                    try { existing.Dispose(); } catch { }
                    runningShells.Remove(singleInstanceKey);
                }
            }
        }

        var exe = FindShellExecutable();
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

            if (!string.IsNullOrWhiteSpace(singleInstanceKey))
            {
                lock (shellProcessesLock)
                {
                    runningShells[singleInstanceKey] = proc;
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
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    private static void TryFocusProcessWindow(Process proc)
    {
        try
        {
            proc.Refresh();
            IntPtr target = proc.MainWindowHandle;
            if (target == IntPtr.Zero)
            {
                uint pid = (uint)proc.Id;
                EnumWindows((hWnd, _) =>
                {
                    GetWindowThreadProcessId(hWnd, out uint wPid);
                    if (wPid == pid && IsWindowVisible(hWnd))
                    {
                        target = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            if (target != IntPtr.Zero)
            {
                if (IsIconic(target))
                    ShowWindow(target, 9); // SW_RESTORE
                else
                    ShowWindow(target, 5); // SW_SHOW
                AllowSetForegroundWindow(proc.Id);
                BringWindowToTop(target);
                SetForegroundWindow(target);
            }
        }
        catch
        {
            // Best-effort foreground activation.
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
                "host.ping" => new JsonObject { ["ok"] = true, ["version"] = "2.2-macos-glass" },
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
                "system.openUrl" => OpenSystemUrl(@params?["url"]?.GetValue<string>()),
                "system.openNativeApp" => new JsonObject { ["ok"] = TryOpenNativeApp(@params?["app"]?.GetValue<string>() ?? string.Empty) },
                "system.runningProcesses" => GetRunningProcesses(),
                "region.search" => await SearchRegionAsync(@params?["query"]?.GetValue<string>()).ConfigureAwait(false),
                "region.setDefault" => await SetDefaultRegionAsync(@params).ConfigureAwait(false),
                "region.clearDefault" => await ClearDefaultRegionAsync().ConfigureAwait(false),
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

    private static string Slug(string typeName)
    {
        var s = Regex.Replace(typeName, "([A-Z]+)([A-Z][a-z])", "$1-$2");
        s = Regex.Replace(s, "(?<=[a-z0-9])([A-Z])", "-$1");
        return s.ToLowerInvariant();
    }

    private JsonObject BuildGalleryCatalog()
    {
        var rawItems = new List<(string CategoryKey, JsonObject Node)>();
        var groups = assemblyProvider.GetAssemblyInfos(Const.WidgetsFolder);

        foreach (var group in groups)
        {
            var info = group.OrderByDescending(a => a.Version).FirstOrDefault();
            if (info == null) continue;
            if (!string.Equals(info.AssemblyName, "DeskWidgets", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(info.AssemblyName, "MacOSWidgets", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var assembly = assemblyProvider.LoadAssembly(info.AssemblyName);
                var locale = assemblyProvider.GetLocaleResourceManager(assembly);

                foreach (var widgetInfo in assembly.GetCustomAttributes<WidgetInfoAttribute>())
                {
                    var catKey = string.IsNullOrWhiteSpace(widgetInfo.Category)
                        ? "WidgetCategory_Uncategorized"
                        : widgetInfo.Category!;
                    var catLabel = Locale.ResourceManager.GetString(catKey, Locale.Culture) ?? catKey;
                    var title = locale?.GetString(widgetInfo.Title ?? string.Empty)
                                ?? widgetInfo.Title
                                ?? widgetInfo.ViewType.Name;
                    var slug = Slug(widgetInfo.ViewType.Name);

                    bool isFreeform = !typeof(DeskCanvas.Core.Interfaces.IFixedSizeWidget).IsAssignableFrom(widgetInfo.ViewType);

                    IReadOnlyList<(int Columns, int Rows)> rawSpans = widgetInfo.PresetSpans.Count > 0
                        ? widgetInfo.PresetSpans
                        : [(widgetInfo.DefaultColumns, widgetInfo.DefaultRows)];
                    var discreteSpans = isFreeform
                        ? new List<(int Columns, int Rows)>()
                        : DiscreteMacOsSpans
                            .Where(d => rawSpans.Any(s => s.Columns == d.Columns && s.Rows == d.Rows))
                            .Select(d => (d.Columns, d.Rows))
                            .ToList();
                    IReadOnlyList<(int Columns, int Rows)> spans = discreteSpans.Count > 0 ? discreteSpans : rawSpans;

                    var spanArr = new JsonArray();
                    foreach (var (c, r) in spans)
                    {
                        spanArr.Add(new JsonObject
                        {
                            ["columns"] = c,
                            ["rows"] = r,
                            ["label"] = isFreeform ? $"自由尺寸 · 默认 {c}×{r}" : FormatDiscreteSpanLabel(c, r),
                            ["previewFile"] = $"{slug}@{c}x{r}.png",
                        });
                    }

                    var defaultPreview = $"{slug}@{widgetInfo.DefaultColumns}x{widgetInfo.DefaultRows}.png";
                    rawItems.Add((catKey, new JsonObject
                    {
                        ["assembly"] = info.AssemblyName,
                        ["subType"] = widgetInfo.ViewType.Name,
                        ["title"] = title,
                        ["slug"] = slug,
                        ["category"] = catKey,
                        ["categoryLabel"] = catLabel,
                        ["defaultColumns"] = widgetInfo.DefaultColumns,
                        ["defaultRows"] = widgetInfo.DefaultRows,
                        ["previewFile"] = defaultPreview,
                        ["spans"] = spanArr,
                    }));
                }
            }
            catch
            {
                // Skip unloadable plugin DLLs without breaking the gallery.
            }
        }

        var orderLookup = GalleryCategoryOrder
            .Select((key, index) => (key, index))
            .ToDictionary(x => x.key, x => x.index, StringComparer.Ordinal);

        var sorted = rawItems
            .OrderBy(x => orderLookup.GetValueOrDefault(x.CategoryKey, 999))
            .ThenBy(x => x.CategoryKey, StringComparer.Ordinal)
            .ToList();

        var itemsArr = new JsonArray();
        var seenCategories = new HashSet<string>(StringComparer.Ordinal);
        var categoriesArr = new JsonArray();

        foreach (var (catKey, node) in sorted)
        {
            itemsArr.Add(node);
            if (seenCategories.Add(catKey))
            {
                categoriesArr.Add(new JsonObject
                {
                    ["key"] = catKey,
                    ["label"] = node["categoryLabel"]?.GetValue<string>() ?? catKey,
                });
            }
        }

        return new JsonObject
        {
            ["categories"] = categoriesArr,
            ["items"] = itemsArr,
        };
    }

    private async Task<JsonNode> PlaceWidgetFromGalleryAsync(JsonObject? @params)
    {
        var assemblyName = @params?["assembly"]?.GetValue<string>();
        var subType = @params?["subType"]?.GetValue<string>();
        var columns = Math.Clamp(@params?["columns"]?.GetValue<int>() ?? 2, 1, 12);
        var rows = Math.Clamp(@params?["rows"]?.GetValue<int>() ?? 2, 1, 12);
        var targetScreenId = @params?["screenId"]?.GetValue<string>();
        var targetDeviceName = @params?["deviceName"]?.GetValue<string>();

        if (string.IsNullOrWhiteSpace(assemblyName) || string.IsNullOrWhiteSpace(subType))
            return new JsonObject { ["placed"] = false, ["error"] = "缺少组件类型参数" };

        JsonObject? outcome = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            displayMonitor.Refresh();
            var attachedList = displayMonitor.Attached;
            var attached = (!string.IsNullOrWhiteSpace(targetScreenId)
                    ? displayMonitor.FindByConfigId(targetScreenId)
                    : null)
                ?? (!string.IsNullOrWhiteSpace(targetDeviceName)
                    ? attachedList.FirstOrDefault(a => string.Equals(a.Identity.DeviceName, targetDeviceName, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? attachedList.FirstOrDefault(a => a.Identity.IsPrimary)
                ?? attachedList.FirstOrDefault();

            if (attached == null)
            {
                outcome = new JsonObject { ["placed"] = false, ["error"] = "未检测到可用显示器" };
                return;
            }

            var screens = layoutProvider.Get();
            var screenConfig = attached.Config is { } matched
                ? screens.FindById(matched.Id) ?? matched
                : displayMonitor.EnsureConfig(attached);

            var area = attached.Screen.WorkingArea;
            var settings = appSettingsProvider.Get();
            var grid = screenConfig.Grid ?? settings.Grid ?? GridSettings.Default;
            var frame = GridMetrics.FrameFor(grid, area.X, area.Y, area.Width, area.Height, attached.Screen.Scaling);

            var relativeLayout = screenConfig.Key == null
                ? screenConfig.Layout.Select(item => item with { X = item.X - area.X, Y = item.Y - area.Y }).ToList()
                : screenConfig.Layout;

            var (col, row) = GridMetrics.FindFirstFitCell(relativeLayout, frame, columns, rows);
            if (col < 0)
            {
                if (settings.Layout.ProhibitOverlap)
                {
                    outcome = new JsonObject { ["placed"] = false, ["error"] = "目标屏幕网格空间已满（已开启禁止组件重叠）" };
                    return;
                }
                col = 0;
                row = 0;
            }

            var width = (int)Math.Round(columns * frame.Cell / frame.Scaling);
            var height = (int)Math.Round(rows * frame.Cell / frame.Scaling);
            var x = frame.GridX + col * frame.Cell;
            var y = frame.GridY + row * frame.Cell;
            if (screenConfig.Key == null)
            {
                x += area.X;
                y += area.Y;
            }

            var widgetLayout = new WidgetLayout(assemblyName, subType, x, y, width, height, null);
            Avalonia.Controls.Window? window = null;
            try
            {
                window = widgetFactory.Add(screenConfig, widgetLayout);
                window.Show();
                (window as Views.Widget)?.PlayPlacementEntrance();
            }
            catch (Exception ex)
            {
                try
                {
                    if (window is Views.Widget failedWidget)
                        failedWidget.RemoveFromIpc();
                    else
                        window?.Close();
                }
                catch { }

                outcome = new JsonObject
                {
                    ["placed"] = false,
                    ["error"] = ex.Message,
                };
                return;
            }

            outcome = new JsonObject
            {
                ["placed"] = true,
                ["screenName"] = screenConfig.DisplayName,
                ["instanceId"] = widgetLayout.InstanceId.ToString(),
            };
        });

        return outcome ?? new JsonObject { ["placed"] = false, ["error"] = "放置失败" };
    }

    private (string Title, string CategoryLabel) ResolveLocalizedWidgetLabel(string assemblyName, string subType) =>
        ResolveLocalizedWidgetLabelStatic(assemblyProvider, assemblyName, subType);

    internal static (string Title, string CategoryLabel) ResolveLocalizedWidgetLabelStatic(
        IAssemblyProvider? provider,
        string assemblyName,
        string subType)
    {
        try
        {
            if (provider != null)
            {
                var assembly = provider.LoadAssembly(assemblyName);
                var locale = provider.GetLocaleResourceManager(assembly);
                var widgetInfo = assembly.GetCustomAttributes<WidgetInfoAttribute>()
                    .FirstOrDefault(a => string.Equals(a.ViewType.Name, subType, StringComparison.Ordinal));
                if (widgetInfo != null)
                {
                    var catKey = string.IsNullOrWhiteSpace(widgetInfo.Category)
                        ? "WidgetCategory_Uncategorized"
                        : widgetInfo.Category!;
                    var catLabel = Locale.ResourceManager.GetString(catKey, Locale.Culture) ?? catKey;
                    var title = locale?.GetString(widgetInfo.Title ?? string.Empty)
                                ?? widgetInfo.Title
                                ?? widgetInfo.ViewType.Name;
                    return (title, catLabel);
                }
            }
        }
        catch
        {
            // Fallback to raw type name if plugin cannot be loaded.
        }

        return (subType, assemblyName);
    }

    private async Task<JsonNode> BuildScreensListAsync(bool refresh)
    {
        JsonObject? result = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (refresh) displayMonitor.Refresh();

            var attachedList = displayMonitor.Attached;
            var screens = layoutProvider.Get();
            var appSettings = appSettingsProvider.Get();
            var globalGrid = appSettings.Grid ?? GridSettings.Default;
            var attachedConfigIds = new HashSet<string>(StringComparer.Ordinal);

            var attachedArr = new JsonArray();
            foreach (var att in attachedList)
            {
                var config = att.Config is { } matched ? screens.FindById(matched.Id) ?? matched : null;
                if (config != null) attachedConfigIds.Add(config.Id);

                var id = att.Identity;
                var effectiveGrid = config?.Grid ?? globalGrid;
                var widgetsArr = new JsonArray();
                if (config?.Layout != null)
                {
                    foreach (var w in config.Layout)
                    {
                        var (localizedTitle, localizedCat) = ResolveLocalizedWidgetLabel(w.Type, w.SubType);
                        widgetsArr.Add(new JsonObject
                        {
                            ["instanceId"] = w.InstanceId.ToString(),
                            ["assembly"] = w.Type,
                            ["type"] = w.SubType,
                            ["title"] = localizedTitle,
                            ["categoryLabel"] = localizedCat,
                            ["width"] = w.Width,
                            ["height"] = w.Height,
                            ["x"] = w.X,
                            ["y"] = w.Y,
                        });
                    }
                }

                attachedArr.Add(new JsonObject
                {
                    ["configId"] = config?.Id,
                    ["deviceName"] = id.DeviceName,
                    ["friendlyName"] = string.IsNullOrWhiteSpace(id.FriendlyName)
                        ? (string.IsNullOrWhiteSpace(id.HardwareId) ? id.DeviceName : id.HardwareId)
                        : id.FriendlyName,
                    ["hardwareId"] = id.HardwareId,
                    ["isPrimary"] = id.IsPrimary,
                    ["isInternal"] = id.PhysicalIdentity?.IsInternal == true,
                    ["bindingStatus"] = id.BindingStatus.ToString(),
                    ["width"] = id.Width,
                    ["height"] = id.Height,
                    ["scalingPercent"] = (int)Math.Round(id.Scaling * 100),
                    ["alias"] = config?.Alias ?? string.Empty,
                    ["displayName"] = !string.IsNullOrWhiteSpace(config?.Alias)
                        ? config!.Alias!
                        : (string.IsNullOrWhiteSpace(id.FriendlyName) ? id.DeviceName : id.FriendlyName),
                    ["hasCustomGrid"] = config?.Grid != null,
                    ["grid"] = new JsonObject
                    {
                        ["columns"] = effectiveGrid.Columns,
                        ["rows"] = effectiveGrid.Rows,
                        ["cellPercent"] = effectiveGrid.CellPercent,
                    },
                    ["hasCustomMargin"] = config?.Margin != null,
                    ["margin"] = config?.Margin ?? appSettings.Dimensions.Margin,
                    ["hasCustomRadius"] = config?.Radius != null,
                    ["radius"] = config?.Radius ?? appSettings.Dimensions.Radius,
                    ["contentScale"] = config?.ContentScale ?? 1.0,
                    ["widgetCount"] = config?.Layout.Count ?? 0,
                    ["widgets"] = widgetsArr,
                });
            }

            var detachedArr = new JsonArray();
            foreach (var cfg in screens.Screens.Where(s => !attachedConfigIds.Contains(s.Id)))
            {
                detachedArr.Add(new JsonObject
                {
                    ["configId"] = cfg.Id,
                    ["displayName"] = cfg.DisplayName,
                    ["alias"] = cfg.Alias ?? string.Empty,
                    ["key"] = cfg.Key ?? string.Empty,
                    ["widgetCount"] = cfg.Layout.Count,
                });
            }

            result = new JsonObject
            {
                ["attached"] = attachedArr,
                ["detached"] = detachedArr,
                ["widgetsHidden"] = widgetFactory.WidgetsHidden,
            };
        });

        return result ?? new JsonObject { ["attached"] = new JsonArray(), ["detached"] = new JsonArray() };
    }

    private async Task<JsonNode> UpdateScreenConfigAsync(JsonObject? @params)
    {
        if (@params == null) return await BuildScreensListAsync(false).ConfigureAwait(false);

        var configId = @params["configId"]?.GetValue<string>();
        var deviceName = @params["deviceName"]?.GetValue<string>();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var screens = layoutProvider.Get();
            ScreenLayout? target = !string.IsNullOrWhiteSpace(configId) ? screens.FindById(configId) : null;

            if (target == null && !string.IsNullOrWhiteSpace(deviceName))
            {
                var attached = displayMonitor.Attached.FirstOrDefault(a =>
                    string.Equals(a.Identity.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
                if (attached != null)
                    target = displayMonitor.EnsureConfig(attached);
            }

            if (target == null) return;

            var next = target;
            if (@params.ContainsKey("alias"))
            {
                var rawAlias = @params["alias"]?.GetValue<string>()?.Trim();
                next = next with { Alias = string.IsNullOrEmpty(rawAlias) ? null : rawAlias };
            }

            if (@params["resetGrid"]?.GetValue<bool>() == true)
            {
                next = next with { Grid = null };
            }
            else if (@params["grid"] is JsonObject gObj)
            {
                var baseGrid = next.Grid ?? appSettingsProvider.Get().Grid ?? GridSettings.Default;
                var cols = Math.Clamp(gObj["columns"]?.GetValue<int>() ?? baseGrid.Columns, 1, 60);
                var rows = Math.Clamp(gObj["rows"]?.GetValue<int>() ?? baseGrid.Rows, 1, 40);
                var cell = Math.Clamp(Math.Round(gObj["cellPercent"]?.GetValue<double>() ?? baseGrid.CellPercent, 2), 0.5, 50.0);
                next = next with { Grid = baseGrid with { Columns = cols, Rows = rows, CellPercent = cell } };
            }

            if (@params["resetMargin"]?.GetValue<bool>() == true)
                next = next with { Margin = null };
            else if (@params["margin"] is JsonValue mVal)
                next = next with { Margin = Math.Clamp(mVal.GetValue<double>(), 0, 48) };

            if (@params["resetRadius"]?.GetValue<bool>() == true)
                next = next with { Radius = null };
            else if (@params["radius"] is JsonValue rVal)
                next = next with { Radius = Math.Clamp(rVal.GetValue<double>(), 0, 64) };

            if (@params["contentScale"] is JsonValue sVal)
                next = next with { ContentScale = Math.Clamp(Math.Round(sVal.GetValue<double>(), 2), 0.2, 3.0) };

            layoutProvider.Save(layoutProvider.Get().UpsertScreen(next));
        });

        return await BuildScreensListAsync(false).ConfigureAwait(false);
    }

    private async Task<JsonNode> OpenScreenGridEditorAsync(JsonObject? @params)
    {
        var configId = @params?["configId"]?.GetValue<string>();
        var deviceName = @params?["deviceName"]?.GetValue<string>();
        var opened = false;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            displayMonitor.Refresh();
            var attached = (!string.IsNullOrWhiteSpace(configId) ? displayMonitor.FindByConfigId(configId) : null)
                ?? (!string.IsNullOrWhiteSpace(deviceName)
                    ? displayMonitor.Attached.FirstOrDefault(a => string.Equals(a.Identity.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? displayMonitor.Attached.FirstOrDefault();

            if (attached == null) return;
            var targetConfig = attached.Config ?? displayMonitor.EnsureConfig(attached);
            new Views.GridEditor(appSettingsProvider, layoutProvider, displayMonitor, targetConfig.Id, attached.Screen).Show();
            opened = true;
        });

        return new JsonObject { ["opened"] = opened };
    }

    private async Task<JsonNode> DeleteDetachedScreenAsync(string? configId)
    {
        if (!string.IsNullOrWhiteSpace(configId))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var screens = layoutProvider.Get();
                var remaining = screens.Screens.Where(s => s.Id != configId).ToList();
                layoutProvider.Save(screens with { Screens = remaining });
            });
        }

        return await BuildScreensListAsync(false).ConfigureAwait(false);
    }

    private async Task<JsonNode> MoveWidgetToScreenAsync(JsonObject? @params)
    {
        var instanceId = @params?["instanceId"]?.GetValue<string>();
        var targetDeviceName = @params?["targetDeviceName"]?.GetValue<string>();
        var targetConfigId = @params?["targetConfigId"]?.GetValue<string>();
        var moved = false;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var screens = layoutProvider.Get();
            var match = FindWidget(screens, instanceId);
            if (match == null || screens == null) return;

            var attached = (!string.IsNullOrWhiteSpace(targetConfigId) ? displayMonitor.FindByConfigId(targetConfigId) : null)
                ?? (!string.IsNullOrWhiteSpace(targetDeviceName)
                    ? displayMonitor.Attached.FirstOrDefault(a => string.Equals(a.Identity.DeviceName, targetDeviceName, StringComparison.OrdinalIgnoreCase))
                    : null);
            if (attached == null) return;

            var targetScreen = attached.Config is { } matched
                ? screens.FindById(matched.Id) ?? matched
                : displayMonitor.EnsureConfig(attached);

            var (sourceScreen, idx, widget) = match.Value;
            if (sourceScreen.Id == targetScreen.Id) return;

            var nextSourceList = new List<WidgetLayout>(sourceScreen.Layout);
            nextSourceList.RemoveAt(idx);
            var nextTargetList = new List<WidgetLayout>(targetScreen.Layout) { widget with { X = 40, Y = 40 } };

            var updated = layoutProvider.Get()
                .UpsertScreen(sourceScreen with { Layout = nextSourceList })
                .UpsertScreen(targetScreen with { Layout = nextTargetList });
            layoutProvider.Save(updated);
            moved = true;
        });

        return new JsonObject { ["moved"] = moved };
    }

    private JsonObject BuildSettingsSnapshot()
    {
        var s = appSettingsProvider.Get();
        var t = s.Theme.NormalizeForSurface();
        var tint = t.EffectiveTint;
        var glass = t.EffectiveLiquidGlass;
        var launcher = s.EffectiveLauncher;
        var focusLink = s.FocusLink ?? FocusLinkSettings.CreateDefault(t.DarkMode, t.AutoTheme);

        var profiles = new JsonArray();
        foreach (var p in profileService.GetProfiles())
            profiles.Add(p);

        var focusWhitelist = new JsonArray();
        foreach (var proc in focusLink.EffectiveWhitelist) focusWhitelist.Add(proc);

        var appVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";

        return new JsonObject
        {
            ["theme"] = new JsonObject
            {
                ["darkMode"] = t.DarkMode.HasValue ? JsonValue.Create(t.DarkMode.Value) : null,
                ["autoTheme"] = t.AutoTheme,
                ["widgetStyle"] = t.EffectiveWidgetStyle.ToString(),
                ["dimWidgets"] = t.EffectiveDimWidgets.ToString(),
                ["fullColorHighlight"] = t.EffectiveFullColorHighlight,
                ["hostAccentColor"] = t.AccentColor,
                ["fontFamily"] = t.FontFamily,
                ["opacityLevel"] = t.OpacityLevel,
                ["textShadowEnabled"] = t.TextShadowEnabled,
                ["textShadowStrength"] = t.TextShadowStrength,
                ["solidBackgroundDark"] = t.SolidBackgroundDark ?? Theme.DefaultSolidBackgroundDark,
                ["solidBackgroundLight"] = t.SolidBackgroundLight ?? Theme.DefaultSolidBackgroundLight,
                ["focusLink"] = new JsonObject
                {
                    ["enabled"] = focusLink.Enabled,
                    ["switchDelayMs"] = focusLink.EffectiveSwitchDelayMs,
                    ["focusedSurface"] = focusLink.FocusedSurface?.ToString() ?? "Follow",
                    ["unfocusedSurface"] = focusLink.UnfocusedSurface?.ToString() ?? "Follow",
                    ["whitelist"] = focusWhitelist,
                },
                ["tint"] = new JsonObject
                {
                    ["enabled"] = tint.Enabled,
                    ["colorHex"] = tint.ColorHex,
                    ["strength"] = tint.Strength,
                },
                ["liquidGlass"] = new JsonObject
                {
                    ["clarity"] = glass.Clarity,
                    ["faceOpacity"] = glass.FaceOpacity,
                    ["faceGain"] = glass.FaceGain,
                    ["faceFill"] = glass.FaceFill,
                    ["rimScale"] = glass.RimScale,
                    ["highlightScale"] = glass.HighlightScale,
                    ["ringScale"] = glass.RingScale,
                    ["edgeBias"] = glass.EdgeBias,
                    ["arcSpread"] = glass.ArcSpread,
                    ["liveSampling"] = glass.LiveSampling,
                    ["liveSamplingInterval"] = glass.LiveSamplingInterval,
                    ["backdropClarity"] = glass.BackdropClarity,
                    ["refractionStrength"] = glass.RefractionStrength,
                    ["lensHeight"] = glass.LensHeight,
                    ["chromaticDispersion"] = glass.ChromaticDispersion,
                    ["edgeBlurScale"] = glass.EdgeBlurScale,
                },
            },
            ["layout"] = new JsonObject
            {
                ["gridMode"] = s.Layout.GridMode.ToString(),
                ["snapSize"] = s.Layout.SnapSize,
                ["lockSize"] = s.Layout.LockSize,
                ["snapPosition"] = s.Layout.SnapPosition,
                ["lockPosition"] = s.Layout.LockPosition,
                ["prohibitOverlap"] = s.Layout.ProhibitOverlap,
            },
            ["dimensions"] = new JsonObject
            {
                ["size"] = s.Dimensions.Size,
                ["margin"] = s.Dimensions.Margin,
                ["radius"] = s.Dimensions.Radius,
            },
            ["region"] = new JsonObject
            {
                ["language"] = s.Region.Language,
                ["defaultRegionName"] = s.DefaultRegion?.Name ?? string.Empty,
            },
            ["launcher"] = new JsonObject
            {
                ["enabled"] = launcher.Enabled,
                ["hotkey"] = launcher.EffectiveHotkey,
                ["searchHotkey"] = launcher.EffectiveSearchHotkey,
                ["takeOverSystemHotkeys"] = launcher.TakeOverSystemHotkeys,
                ["searchPlaceholder"] = launcher.SearchPlaceholder ?? string.Empty,
                ["columns"] = launcher.Columns,
                ["height"] = launcher.Height,
                ["gapPercent"] = launcher.GapPercent,
                ["rowGapPercent"] = launcher.RowGapPercent,
                ["cornerRadius"] = launcher.CornerRadius,
                ["useWidgetCornerRadius"] = launcher.UseWidgetCornerRadius,
                ["fileSearch"] = launcher.FileSearch,
                ["autoStartEverything"] = launcher.AutoStartEverything,
                ["recentApps"] = launcher.RecentApps,
                ["spaceShowsRecentLaunches"] = launcher.SpaceShowsRecentLaunches,
                ["spaceRecentLaunchesCount"] = launcher.SpaceRecentLaunchesCount,
                ["sortMode"] = launcher.SortMode.ToString(),
                ["previewBar"] = launcher.PreviewBar,
                ["animateSummon"] = launcher.AnimateSummon,
                ["clipboardHistory"] = launcher.ClipboardHistory,
                ["clipboardRetentionDays"] = launcher.ClipboardRetentionDays,
                ["showNames"] = launcher.ShowNames,
                ["nameLines"] = launcher.NameLines,
                ["useGlobalTheme"] = launcher.UseGlobalTheme,
                ["glassSampleScreen"] = launcher.GlassSampleScreen,
                ["webSearch"] = launcher.WebSearch,
                ["searchEngine"] = launcher.EffectiveSearchEngine,
                ["searchEngineUrl"] = launcher.SearchEngineUrl ?? string.Empty,
                ["webResultCount"] = launcher.WebResultCount,
                ["blockFullscreen"] = launcher.BlockFullscreen,
                ["folder"] = launcher.EffectiveFolder,
            },
            ["general"] = new JsonObject
            {
                ["runOnStartup"] = s.RunOnStartup,
                ["showTrayIcon"] = s.ShowTrayIcon,
                ["fullscreenBehavior"] = (s.FullscreenBehavior ?? FullscreenBehavior.Hide).ToString(),
                ["activeProfile"] = profileService.GetActiveProfile(),
                ["profiles"] = profiles,
            },
            ["advanced"] = new JsonObject
            {
                ["httpProxy"] = s.HttpProxy ?? "auto",
                ["updateInterval"] = s.UpdateInterval.ToString(),
                ["updateUrl"] = s.EffectiveUpdateUrl,
                ["dataFolder"] = Const.DataFolder,
                ["cacheFolder"] = Const.CacheFolder,
                ["profilesFolder"] = Const.ProfilesFolder,
                ["appVersion"] = appVersion,
                ["lastUpdateStatus"] = s.LastUpdateCheckStatus ?? string.Empty,
            },
        };
    }

    private async Task<JsonNode> ApplySettingsPatchAsync(JsonObject? patch)
    {
        if (patch == null) return BuildSettingsSnapshot();

        var current = appSettingsProvider.Get();
        var theme = current.Theme;
        var layout = current.Layout;
        var dimensions = current.Dimensions;
        var region = current.Region;
        var launcher = current.EffectiveLauncher;
        var runOnStartup = current.RunOnStartup;
        var showTrayIcon = current.ShowTrayIcon;
        var fullscreen = current.FullscreenBehavior;
        var httpProxy = current.HttpProxy;
        var updateInterval = current.UpdateInterval;
        var updateUrl = current.UpdateUrl;

        if (patch["theme"] is JsonObject t)
        {
            if (t["themeMode"] is JsonValue modeVal)
            {
                theme = (modeVal.GetValue<string>() ?? string.Empty).ToLowerInvariant() switch
                {
                    "auto" => theme with { AutoTheme = true },
                    "light" => theme with { AutoTheme = false, DarkMode = false },
                    "dark" => theme with { AutoTheme = false, DarkMode = true },
                    "system" => theme with { AutoTheme = false, DarkMode = null },
                    _ => theme,
                };
            }
            else
            {
                if (t.ContainsKey("darkMode"))
                    theme = theme with { DarkMode = t["darkMode"] is JsonValue dmVal ? dmVal.GetValue<bool>() : (bool?)null };
                if (t["autoTheme"] is JsonValue autoVal)
                    theme = theme with { AutoTheme = autoVal.GetValue<bool>() };
            }
            if (t["widgetStyle"] is JsonValue wsVal && Enum.TryParse<WidgetStyle>(wsVal.GetValue<string>(), true, out var ws))
            {
                var mappedSurface = ws switch
                {
                    WidgetStyle.Clear => SurfaceStyle.LiquidGlass,
                    WidgetStyle.Tinted => SurfaceStyle.Tinted,
                    _ => SurfaceStyle.FullColor,
                };
                theme = theme with { WidgetStyle = ws, Surface = mappedSurface };
            }
            if (t["dimWidgets"] is JsonValue dwVal && Enum.TryParse<DimWidgetsMode>(dwVal.GetValue<string>(), true, out var dw))
                theme = theme with { DimWidgets = dw };
            if (t.ContainsKey("hostAccentColor"))
                theme = theme with { AccentColor = t["hostAccentColor"]?.GetValue<string?>() };
            if (t["fontFamily"] is JsonValue ffVal)
                theme = theme with { FontFamily = ffVal.GetValue<string>() };
            if (t["opacityLevel"] is JsonValue opVal)
                theme = theme with { OpacityLevel = opVal.GetValue<double>() };
            if (t["textShadowEnabled"] is JsonValue tsVal)
                theme = theme with { TextShadowEnabled = tsVal.GetValue<bool>() };
            if (t["textShadowStrength"] is JsonValue tssVal)
                theme = theme with { TextShadowStrength = tssVal.GetValue<double>() };
            if (t["fullColorHighlight"] is JsonValue fchVal)
                theme = theme with { FullColorHighlight = Math.Clamp(fchVal.GetValue<double>(), 0.0, 200.0) };
            if (t["tint"] is JsonObject tintObj)
            {
                var curTint = theme.EffectiveTint;
                string? nextColorHex = curTint.ColorHex;
                if (tintObj["clearColor"]?.GetValue<bool>() == true)
                {
                    nextColorHex = null;
                }
                else if (tintObj.ContainsKey("colorHex"))
                {
                    var rawNode = tintObj["colorHex"];
                    var parsed = rawNode == null ? null : rawNode.GetValue<string?>();
                    nextColorHex = string.IsNullOrWhiteSpace(parsed) ? null : parsed.Trim();
                }

                theme = theme with
                {
                    Tint = new TintSettings(
                        ColorHex: nextColorHex,
                        Strength: tintObj["strength"]?.GetValue<double>() ?? curTint.Strength,
                        Enabled: tintObj["enabled"]?.GetValue<bool>() ?? curTint.Enabled).Normalize(),
                };
            }
            if (t.ContainsKey("solidBackgroundDark"))
                theme = theme with { SolidBackgroundDark = t["solidBackgroundDark"]?.GetValue<string?>() };
            if (t.ContainsKey("solidBackgroundLight"))
                theme = theme with { SolidBackgroundLight = t["solidBackgroundLight"]?.GetValue<string?>() };
            if (t["liquidGlass"] is JsonObject lgObj)
            {
                var curGlass = theme.EffectiveLiquidGlass;
                theme = theme with
                {
                    LiquidGlass = (curGlass with
                    {
                        Clarity = lgObj["clarity"]?.GetValue<double>() ?? curGlass.Clarity,
                        FaceOpacity = lgObj["faceOpacity"]?.GetValue<double>() ?? curGlass.FaceOpacity,
                        FaceGain = lgObj["faceGain"]?.GetValue<double>() ?? curGlass.FaceGain,
                        FaceFill = lgObj["faceFill"]?.GetValue<double>() ?? curGlass.FaceFill,
                        RimScale = lgObj["rimScale"]?.GetValue<double>() ?? curGlass.RimScale,
                        HighlightScale = lgObj["highlightScale"]?.GetValue<double>() ?? curGlass.HighlightScale,
                        RingScale = lgObj["ringScale"]?.GetValue<double>() ?? curGlass.RingScale,
                        EdgeBias = lgObj["edgeBias"]?.GetValue<double>() ?? curGlass.EdgeBias,
                        ArcSpread = lgObj["arcSpread"]?.GetValue<double>() ?? curGlass.ArcSpread,
                        LiveSampling = lgObj["liveSampling"]?.GetValue<bool>() ?? curGlass.LiveSampling,
                        LiveSamplingInterval = lgObj["liveSamplingInterval"]?.GetValue<int>() ?? curGlass.LiveSamplingInterval,
                        BackdropClarity = lgObj["backdropClarity"]?.GetValue<double>() ?? curGlass.BackdropClarity,
                        RefractionStrength = lgObj["refractionStrength"]?.GetValue<double>() ?? curGlass.RefractionStrength,
                        LensHeight = lgObj["lensHeight"]?.GetValue<double>() ?? curGlass.LensHeight,
                        ChromaticDispersion = lgObj["chromaticDispersion"]?.GetValue<double>() ?? curGlass.ChromaticDispersion,
                        EdgeBlurScale = lgObj["edgeBlurScale"]?.GetValue<double>() ?? curGlass.EdgeBlurScale,
                    }).Normalize(),
                };
            }
        }

        var focusLink = current.FocusLink ?? FocusLinkSettings.CreateDefault(theme.DarkMode, theme.AutoTheme);
        if (patch["theme"] is JsonObject tFocus && tFocus["focusLink"] is JsonObject flObj)
        {
            SurfaceStyle? ParseSurfaceOpt(string? raw) =>
                string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "Follow", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Enum.TryParse<SurfaceStyle>(raw, true, out var parsed) ? parsed : null;

            string[]? parsedWhitelist = focusLink.Whitelist;
            if (flObj["whitelist"] is JsonArray wlArr)
            {
                var dedup = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in wlArr)
                {
                    var raw = item?.GetValue<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        raw = raw[..^4];
                    if (raw.Length > 0 && seen.Add(raw))
                        dedup.Add(raw);
                }
                parsedWhitelist = dedup.ToArray();
            }

            focusLink = focusLink with
            {
                Enabled = flObj["enabled"]?.GetValue<bool>() ?? focusLink.Enabled,
                SwitchDelayMs = Math.Clamp(flObj["switchDelayMs"]?.GetValue<int>() ?? focusLink.EffectiveSwitchDelayMs, 0, 1000),
                FocusedSurface = flObj.ContainsKey("focusedSurface") ? ParseSurfaceOpt(flObj["focusedSurface"]?.GetValue<string?>()) : focusLink.FocusedSurface,
                UnfocusedSurface = flObj.ContainsKey("unfocusedSurface") ? ParseSurfaceOpt(flObj["unfocusedSurface"]?.GetValue<string?>()) : focusLink.UnfocusedSurface,
                Whitelist = parsedWhitelist,
            };
        }

        if (patch["layout"] is JsonObject l)
        {
            layout = layout with
            {
                GridMode = l["gridMode"] is JsonValue gm && Enum.TryParse<GridMode>(gm.GetValue<string>(), true, out var parsedGm) ? parsedGm : layout.GridMode,
                SnapSize = l["snapSize"]?.GetValue<bool>() ?? layout.SnapSize,
                LockSize = l["lockSize"]?.GetValue<bool>() ?? layout.LockSize,
                SnapPosition = l["snapPosition"]?.GetValue<bool>() ?? layout.SnapPosition,
                LockPosition = l["lockPosition"]?.GetValue<bool>() ?? layout.LockPosition,
                ProhibitOverlap = l["prohibitOverlap"]?.GetValue<bool>() ?? layout.ProhibitOverlap,
            };
        }

        if (patch["dimensions"] is JsonObject d)
        {
            dimensions = dimensions with
            {
                Size = Math.Clamp(d["size"]?.GetValue<int>() ?? dimensions.Size, 40, 140),
                Margin = Math.Clamp(d["margin"]?.GetValue<int>() ?? dimensions.Margin, 0, 48),
                Radius = Math.Clamp(d["radius"]?.GetValue<int>() ?? dimensions.Radius, 0, 64),
            };
        }

        if (patch["region"] is JsonObject r && r["language"] is JsonValue langVal)
        {
            region = region with { Language = langVal.GetValue<string>() };
        }

        if (patch["launcher"] is JsonObject ln)
        {
            launcher = (launcher with
            {
                Enabled = ln["enabled"]?.GetValue<bool>() ?? launcher.Enabled,
                Hotkey = ln["hotkey"] is JsonValue hk ? hk.GetValue<string>() : launcher.Hotkey,
                SearchHotkey = ln["searchHotkey"] is JsonValue shk ? shk.GetValue<string>() : launcher.SearchHotkey,
                TakeOverSystemHotkeys = ln["takeOverSystemHotkeys"]?.GetValue<bool>() ?? launcher.TakeOverSystemHotkeys,
                SearchPlaceholder = ln.ContainsKey("searchPlaceholder") ? ln["searchPlaceholder"]?.GetValue<string?>() : launcher.SearchPlaceholder,
                Columns = ln["columns"]?.GetValue<int>() ?? launcher.Columns,
                Height = ln["height"]?.GetValue<int>() ?? launcher.Height,
                GapPercent = ln["gapPercent"]?.GetValue<int>() ?? launcher.GapPercent,
                RowGapPercent = ln["rowGapPercent"]?.GetValue<int>() ?? launcher.RowGapPercent,
                CornerRadius = ln["cornerRadius"]?.GetValue<int>() ?? launcher.CornerRadius,
                UseWidgetCornerRadius = ln["useWidgetCornerRadius"]?.GetValue<bool>() ?? launcher.UseWidgetCornerRadius,
                FileSearch = ln["fileSearch"]?.GetValue<bool>() ?? launcher.FileSearch,
                AutoStartEverything = ln["autoStartEverything"]?.GetValue<bool>() ?? launcher.AutoStartEverything,
                RecentApps = ln["recentApps"]?.GetValue<bool>() ?? launcher.RecentApps,
                SpaceShowsRecentLaunches = ln["spaceShowsRecentLaunches"]?.GetValue<bool>() ?? launcher.SpaceShowsRecentLaunches,
                SpaceRecentLaunchesCount = ln["spaceRecentLaunchesCount"]?.GetValue<int>() ?? launcher.SpaceRecentLaunchesCount,
                SortMode = ln["sortMode"] is JsonValue sm && Enum.TryParse<LauncherSortMode>(sm.GetValue<string>(), true, out var parsedSm) ? parsedSm : launcher.SortMode,
                PreviewBar = ln["previewBar"]?.GetValue<bool>() ?? launcher.PreviewBar,
                AnimateSummon = ln["animateSummon"]?.GetValue<bool>() ?? launcher.AnimateSummon,
                ClipboardHistory = ln["clipboardHistory"]?.GetValue<bool>() ?? launcher.ClipboardHistory,
                ClipboardRetentionDays = ln["clipboardRetentionDays"]?.GetValue<int>() ?? launcher.ClipboardRetentionDays,
                ShowNames = ln["showNames"]?.GetValue<bool>() ?? launcher.ShowNames,
                NameLines = ln["nameLines"]?.GetValue<int>() ?? launcher.NameLines,
                UseGlobalTheme = ln["useGlobalTheme"]?.GetValue<bool>() ?? launcher.UseGlobalTheme,
                GlassSampleScreen = ln["glassSampleScreen"]?.GetValue<bool>() ?? launcher.GlassSampleScreen,
                WebSearch = ln["webSearch"]?.GetValue<bool>() ?? launcher.WebSearch,
                SearchEngine = ln["searchEngine"] is JsonValue se ? se.GetValue<string>() : launcher.SearchEngine,
                SearchEngineUrl = ln.ContainsKey("searchEngineUrl") ? ln["searchEngineUrl"]?.GetValue<string?>() : launcher.SearchEngineUrl,
                WebResultCount = ln["webResultCount"]?.GetValue<int>() ?? launcher.WebResultCount,
                BlockFullscreen = ln["blockFullscreen"]?.GetValue<bool>() ?? launcher.BlockFullscreen,
            }).Normalize();
        }

        if (patch["general"] is JsonObject g)
        {
            if (g["runOnStartup"] is JsonValue ros) runOnStartup = ros.GetValue<bool>();
            if (g["showTrayIcon"] is JsonValue sti) showTrayIcon = sti.GetValue<bool>();
            if (g["fullscreenBehavior"] is JsonValue fb && Enum.TryParse<FullscreenBehavior>(fb.GetValue<string>(), true, out var parsedFb))
                fullscreen = parsedFb;
        }

        if (patch["advanced"] is JsonObject adv)
        {
            if (adv["httpProxy"] is JsonValue hp)
                httpProxy = hp.GetValue<string>();
            if (adv["updateInterval"] is JsonValue ui && Enum.TryParse<UpdateCheckInterval>(ui.GetValue<string>(), true, out var parsedUi))
                updateInterval = parsedUi;
            if (adv.ContainsKey("updateUrl"))
                updateUrl = adv["updateUrl"]?.GetValue<string?>();
        }

        var normalizedTheme = theme.NormalizeForSurface();
        var updated = current.WithThemeForSurface(normalizedTheme.EffectiveSurface, normalizedTheme) with
        {
            Theme = normalizedTheme,
            FocusLink = focusLink,
            Layout = layout,
            Dimensions = dimensions,
            Region = region,
            Launcher = launcher,
            RunOnStartup = runOnStartup,
            ShowTrayIcon = showTrayIcon,
            FullscreenBehavior = fullscreen,
            HttpProxy = httpProxy,
            UpdateInterval = updateInterval,
            UpdateUrl = updateUrl,
        };

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            appSettingsProvider.Save(updated);
            if (!string.Equals(current.Region.Language, updated.Region.Language, StringComparison.OrdinalIgnoreCase))
            {
                localeService.SetCulture(updated.Region.Language);
            }
            themeService.Apply(updated);
        });

        return BuildSettingsSnapshot();
    }

    private JsonObject BuildWidgetsList()
    {
        var items = new JsonArray();
        var screensLayout = layoutProvider.Get();
        if (screensLayout?.Screens != null)
        {
            foreach (var screen in screensLayout.Screens)
            {
                foreach (var w in screen.Layout)
                {
                    items.Add(new JsonObject
                    {
                        ["instanceId"] = w.InstanceId.ToString(),
                        ["screenId"] = screen.Id,
                        ["screenName"] = screen.DisplayName,
                        ["assembly"] = w.Type,
                        ["type"] = w.SubType,
                        ["width"] = w.Width,
                        ["height"] = w.Height,
                        ["hasModel"] = w.Settings.HasValue,
                    });
                }
            }
        }

        return new JsonObject
        {
            ["widgets"] = items,
            ["widgetsHidden"] = widgetFactory.WidgetsHidden,
        };
    }

    private (ScreenLayout Screen, int Index, WidgetLayout Widget)? FindWidget(ScreensLayout? screensLayout, string? instanceId)
    {
        if (screensLayout?.Screens == null || !Guid.TryParse(instanceId, out var id))
            return null;

        foreach (var screen in screensLayout.Screens)
        {
            for (var i = 0; i < screen.Layout.Count; i++)
            {
                if (screen.Layout[i].InstanceId == id)
                    return (screen, i, screen.Layout[i]);
            }
        }

        return null;
    }

    private async Task<JsonObject> BuildWidgetSchemaAsync(string? instanceId)
    {
        var match = FindWidget(layoutProvider.Get(), instanceId);
        if (match == null)
        {
            return new JsonObject
            {
                ["found"] = false,
                ["instanceId"] = instanceId,
                ["sections"] = new JsonArray(),
            };
        }

        (int Columns, int Rows)? currentSpan = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var live = FindLiveWidgetWindow(instanceId);
            if (live != null)
                currentSpan = live.CurrentSpan;
        });

        return WidgetSettingsSchemaRegistry.Build(match.Value.Widget, currentSpan);
    }

    private static Views.Widget? FindLiveWidgetWindow(string? instanceId)
    {
        if (!Guid.TryParse(instanceId, out var id)) return null;
        if (Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            return null;
        foreach (var w in desktop.Windows)
        {
            if (w is Views.Widget widget && widget.WidgetInstanceId == id)
                return widget;
        }
        return null;
    }

    private async Task<JsonNode> OpenNativeWidgetSettingsAsync(string? instanceId)
    {
        var opened = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var live = FindLiveWidgetWindow(instanceId);
            if (live != null)
            {
                live.OpenNativeEditWidget();
                opened = true;
            }
        });
        return new JsonObject { ["opened"] = opened };
    }

    private async Task<JsonNode> UpdateWidgetSettingsAsync(JsonObject? @params)
    {
        var instanceId = @params?["instanceId"]?.GetValue<string>();
        var fields = @params?["fields"] as JsonObject;
        if (string.IsNullOrWhiteSpace(instanceId) || fields == null)
            return new JsonObject { ["updated"] = false };

        var updated = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var screensLayout = layoutProvider.Get();
            var match = FindWidget(screensLayout, instanceId);
            if (match == null || screensLayout == null) return;

            var (screen, idx, target) = match.Value;
            var modelObj = target.Settings is { ValueKind: JsonValueKind.Object } existing
                ? JsonNode.Parse(existing.GetRawText())?.AsObject() ?? new JsonObject()
                : new JsonObject();

            int? requestedW = null;
            int? requestedH = null;
            foreach (var kv in fields)
            {
                if (string.Equals(kv.Key, "__widgetWidth", StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    try { requestedW = Math.Clamp(kv.Value.GetValue<int>(), 1, 24); } catch { }
                    continue;
                }
                if (string.Equals(kv.Key, "__widgetHeight", StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    try { requestedH = Math.Clamp(kv.Value.GetValue<int>(), 1, 24); } catch { }
                    continue;
                }
                modelObj[kv.Key] = kv.Value?.DeepClone();
            }

            using var doc = JsonDocument.Parse(modelObj.ToJsonString());
            var cloned = doc.RootElement.Clone();
            var live = FindLiveWidgetWindow(instanceId);
            if (live != null)
            {
                live.ApplySettingsFromIpc(cloned);
                if (requestedW.HasValue || requestedH.HasValue)
                {
                    var (curCols, curRows) = live.CurrentSpan;
                    var nextW = requestedW ?? curCols;
                    var nextH = requestedH ?? curRows;
                    live.ResizeFromIpc(nextW, nextH);
                }
                updated = true;
                return;
            }

            var nextWidget = target with
            {
                Settings = cloned,
                Width = requestedW ?? target.Width,
                Height = requestedH ?? target.Height,
            };
            var nextList = new List<WidgetLayout>(screen.Layout) { [idx] = nextWidget };
            var nextScreens = screensLayout.WithScreen(screen with { Layout = nextList });
            layoutProvider.Save(nextScreens);
            updated = true;
        });

        return new JsonObject { ["updated"] = updated };
    }

    private async Task<JsonNode> ResizeWidgetAsync(JsonObject? @params)
    {
        var instanceId = @params?["instanceId"]?.GetValue<string>();
        var width = @params?["width"]?.GetValue<int>() ?? 0;
        var height = @params?["height"]?.GetValue<int>() ?? 0;
        if (string.IsNullOrWhiteSpace(instanceId) || width <= 0 || height <= 0)
            return new JsonObject { ["resized"] = false };

        var resized = false;
        var finalW = Math.Clamp(width, 1, 24);
        var finalH = Math.Clamp(height, 1, 24);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var live = FindLiveWidgetWindow(instanceId);
            var screensLayout = layoutProvider.Get();
            var match = FindWidget(screensLayout, instanceId);
            if (match != null)
            {
                var allowed = ResolveAllowedDiscreteSpans(match.Value.Widget, live);
                if (allowed.Count > 0 && !allowed.Any(a => a.Columns == finalW && a.Rows == finalH))
                {
                    var nearest = allowed
                        .OrderBy(a => Math.Abs(a.Columns - finalW) + Math.Abs(a.Rows - finalH))
                        .First();
                    finalW = nearest.Columns;
                    finalH = nearest.Rows;
                }
            }

            if (live != null)
            {
                var (c, r) = live.ResizeFromIpc(finalW, finalH);
                finalW = c;
                finalH = r;
                resized = true;
                return;
            }

            if (match == null || screensLayout == null) return;

            var (screen, idx, target) = match.Value;
            var nextWidget = target with { Width = finalW, Height = finalH };
            var nextList = new List<WidgetLayout>(screen.Layout) { [idx] = nextWidget };
            layoutProvider.Save(screensLayout.WithScreen(screen with { Layout = nextList }));
            resized = true;
        });

        return new JsonObject { ["resized"] = resized, ["width"] = finalW, ["height"] = finalH };
    }

    private async Task<JsonNode> RemoveWidgetAsync(string? instanceId)
    {
        var removed = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var live = FindLiveWidgetWindow(instanceId);
            if (live != null)
            {
                live.RemoveFromIpc();
                removed = true;
                return;
            }

            var screensLayout = layoutProvider.Get();
            var match = FindWidget(screensLayout, instanceId);
            if (match == null || screensLayout == null) return;

            var (screen, idx, _) = match.Value;
            var nextList = new List<WidgetLayout>(screen.Layout);
            nextList.RemoveAt(idx);
            layoutProvider.Save(screensLayout.WithScreen(screen with { Layout = nextList }));
            removed = true;
        });

        return new JsonObject { ["removed"] = removed };
    }

    private async Task<JsonNode> ToggleWidgetsHiddenAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            widgetFactory.SetWidgetsHidden(!widgetFactory.WidgetsHidden);
        });
        return new JsonObject { ["widgetsHidden"] = widgetFactory.WidgetsHidden };
    }

    private async Task<JsonNode> OpenWidgetEditorFromShellAsync(string? instanceId)
    {
        var opened = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!string.IsNullOrWhiteSpace(instanceId))
            {
                opened = TryOpenWidgetSettings(instanceId);
            }
        });
        return new JsonObject { ["opened"] = opened };
    }

    private JsonObject BuildMenuActions(string target, string? instanceId)
    {
        var settings = appSettingsProvider.Get();
        var items = new JsonArray();
        var allowedSpansArr = new JsonArray();
        int? width = null;
        int? height = null;
        string? widgetTitle = null;

        if (string.Equals(target, "tray", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(MenuItemNode("open_gallery", "打开组件库", "grid", false));
            items.Add(MenuItemNode("open_settings", "软件设置", "sliders", false));
            items.Add(MenuItemNode("toggle_widgets", widgetFactory.WidgetsHidden ? "显示桌面小组件" : "隐藏桌面小组件", "eye", false));
            items.Add(MenuItemNode("refresh_glass", "刷新液态玻璃采样", "refresh", false));
            items.Add(MenuItemNode("toggle_tray_icon", settings.ShowTrayIcon ? "隐藏托盘图标" : "显示托盘图标", "monitor", false));
            items.Add(MenuItemNode("exit", "退出 DeskCanvas", "power", true));
        }
        else
        {
            var match = FindWidget(layoutProvider.Get(), instanceId);
            if (match != null)
            {
                width = match.Value.Widget.Width;
                height = match.Value.Widget.Height;
                var schema = WidgetSettingsSchemaRegistry.Build(match.Value.Widget);
                widgetTitle = schema["title"]?.GetValue<string>();

                var live = FindLiveWidgetWindow(instanceId);
                foreach (var (c, r, lbl) in ResolveAllowedDiscreteSpans(match.Value.Widget, live))
                {
                    allowedSpansArr.Add(new JsonObject
                    {
                        ["columns"] = c,
                        ["rows"] = r,
                        ["label"] = lbl,
                    });
                }
            }

            items.Add(MenuItemNode("edit_widget", "组件设置", "sliders", false));
            items.Add(MenuItemNode("open_gallery", "添加更多小组件", "grid", false));
            items.Add(MenuItemNode("toggle_lock_position", settings.Layout.LockPosition ? "解锁组件位置" : "锁定组件位置", "lock", false));
            if (!settings.ShowTrayIcon)
                items.Add(MenuItemNode("toggle_tray_icon", "恢复显示托盘图标", "monitor", false));
            items.Add(MenuItemNode("open_settings", "软件设置", "settings", false));
            items.Add(MenuItemNode("remove_widget", "移除小组件", "trash", true));
        }

        return new JsonObject
        {
            ["target"] = target,
            ["instanceId"] = instanceId,
            ["widgetTitle"] = widgetTitle,
            ["width"] = width,
            ["height"] = height,
            ["allowedSpans"] = allowedSpansArr,
            ["items"] = items,
        };
    }

    private static JsonObject MenuItemNode(string id, string label, string icon, bool danger) => new()
    {
        ["id"] = id,
        ["label"] = label,
        ["icon"] = icon,
        ["danger"] = danger,
    };

    private async Task<JsonNode> ExecuteMenuActionAsync(JsonObject? @params)
    {
        var action = @params?["action"]?.GetValue<string>() ?? string.Empty;
        var instanceId = @params?["instanceId"]?.GetValue<string>();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            switch (action)
            {
                case "open_gallery":
                    OpenAppSettings("gallery");
                    break;
                case "open_settings":
                    OpenAppSettings("appearance");
                    break;
                case "edit_widget":
                    if (!string.IsNullOrWhiteSpace(instanceId)) TryOpenWidgetSettings(instanceId);
                    break;
                case "toggle_widgets":
                    widgetFactory.SetWidgetsHidden(!widgetFactory.WidgetsHidden);
                    break;
                case "toggle_tray_icon":
                {
                    var s = appSettingsProvider.Get();
                    appSettingsProvider.Save(s with { ShowTrayIcon = !s.ShowTrayIcon });
                    break;
                }
                case "toggle_lock_position":
                {
                    var s = appSettingsProvider.Get();
                    appSettingsProvider.Save(s with { Layout = s.Layout with { LockPosition = !s.Layout.LockPosition } });
                    break;
                }
                case "toggle_lock_size":
                {
                    var s = appSettingsProvider.Get();
                    appSettingsProvider.Save(s with { Layout = s.Layout with { LockSize = !s.Layout.LockSize } });
                    break;
                }
                case "refresh_glass":
                    Views.Controls.LiquidGlassSurface.RefreshAll();
                    break;
                case "refresh_widgets":
                    Views.Controls.LiquidGlassSurface.RefreshAllImmediate();
                    if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime dt)
                    {
                        foreach (var w in dt.Windows)
                        {
                            if (w is Views.Widget widget)
                                widget.RefreshFromIpc();
                        }
                    }
                    break;
                case "remove_widget":
                {
                    var screensLayout = layoutProvider.Get();
                    var match = FindWidget(screensLayout, instanceId);
                    if (match == null || screensLayout == null) break;
                    var (screen, idx, _) = match.Value;
                    var nextList = new List<WidgetLayout>(screen.Layout);
                    nextList.RemoveAt(idx);
                    layoutProvider.Save(screensLayout.WithScreen(screen with { Layout = nextList }));
                    break;
                }
                case "exit":
                    AppShutdown.Request();
                    break;
            }
        });

        return new JsonObject { ["executed"] = action };
    }

    private JsonObject BuildProfilesList()
    {
        var arr = new JsonArray();
        foreach (var name in profileService.GetProfiles()) arr.Add(name);
        return new JsonObject
        {
            ["active"] = profileService.GetActiveProfile(),
            ["profiles"] = arr,
        };
    }

    private async Task<JsonNode> SwitchProfileAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["switched"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.SwitchProfile(name);
        });

        return new JsonObject { ["switched"] = ok, ["active"] = profileService.GetActiveProfile() };
    }

    private async Task<JsonNode> CreateProfileAsync(JsonObject? @params)
    {
        var name = @params?["name"]?.GetValue<string>()?.Trim();
        var copyCurrent = @params?["copyCurrent"]?.GetValue<bool>() ?? true;
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["created"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.CreateProfile(name, copyCurrent);
        });

        return BuildProfilesList().Also(o => o["created"] = ok);
    }

    private async Task<JsonNode> DuplicateProfileAsync(JsonObject? @params)
    {
        var sourceName = @params?["sourceName"]?.GetValue<string>()?.Trim();
        var newName = @params?["newName"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(newName))
            return new JsonObject { ["duplicated"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.CreateProfile(newName, copyCurrent: string.Equals(sourceName, profileService.GetActiveProfile(), StringComparison.OrdinalIgnoreCase));
        });

        return BuildProfilesList().Also(o => o["duplicated"] = ok);
    }

    private async Task<JsonNode> RenameProfileAsync(JsonObject? @params)
    {
        var oldName = @params?["oldName"]?.GetValue<string>()?.Trim();
        var newName = @params?["newName"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName))
            return new JsonObject { ["renamed"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.RenameProfile(oldName, newName);
        });

        return BuildProfilesList().Also(o => o["renamed"] = ok);
    }

    private async Task<JsonNode> DeleteProfileAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new JsonObject { ["deleted"] = false };

        var ok = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ok = profileService.DeleteProfile(name);
        });

        return BuildProfilesList().Also(o => o["deleted"] = ok);
    }

    private async Task<JsonNode> OpenWallpaperAlignAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            new Views.WallpaperAlignDialog(appSettingsProvider).Show();
        });
        return new JsonObject { ["opened"] = true };
    }

    private async Task<JsonNode> ResetGlassFaceAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            var g = cur.Theme.EffectiveLiquidGlass with { FaceOpacity = 100, FaceGain = 100, FaceFill = 100 };
            var updated = cur with { Theme = cur.Theme with { LiquidGlass = g.Normalize() } };
            appSettingsProvider.Save(updated);
            themeService.Apply(updated);
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> ResetLiquidGlassAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            var updated = cur with { Theme = cur.Theme with { LiquidGlass = new LiquidGlassSettings() } };
            appSettingsProvider.Save(updated);
            themeService.Apply(updated);
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> RefreshGlassWallpaperAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Views.Controls.LiquidGlassSurface.RefreshAll();
        });
        return new JsonObject { ["refreshed"] = true };
    }

    private static readonly System.Net.Http.HttpClient RegionHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private async Task<JsonNode> SearchRegionAsync(string? query)
    {
        var q = (query ?? string.Empty).Trim();
        var arr = new JsonArray();
        if (string.IsNullOrEmpty(q)) return new JsonObject { ["results"] = arr };

        var lang = System.Threading.Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName;
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(q)}&count=8&language={Uri.EscapeDataString(lang)}&format=json";
        using var resp = await RegionHttp.GetAsync(url).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in results.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var admin1 = item.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? string.Empty : string.Empty;
                var country = item.TryGetProperty("country", out var co) ? co.GetString() ?? string.Empty : string.Empty;
                var lat = item.TryGetProperty("latitude", out var la) ? la.GetDouble() : 0;
                var lon = item.TryGetProperty("longitude", out var lo) ? lo.GetDouble() : 0;
                var sub = string.Join(" · ", new[] { admin1, country }.Where(x => !string.IsNullOrWhiteSpace(x)));
                arr.Add(new JsonObject
                {
                    ["name"] = name,
                    ["subtitle"] = sub,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                });
            }
        }
        return new JsonObject { ["results"] = arr };
    }

    private async Task<JsonNode> SetDefaultRegionAsync(JsonObject? @params)
    {
        var name = (@params?["name"]?.GetValue<string>() ?? string.Empty).Trim();
        var lat = @params?["latitude"]?.GetValue<double>() ?? 0;
        var lon = @params?["longitude"]?.GetValue<double>() ?? 0;
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("地区名称不能为空");

        var region = new DefaultRegion(name, lat, lon);
        if (!region.IsValid) throw new ArgumentException("经纬度无效");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            appSettingsProvider.Save(cur with { DefaultRegion = region.Normalized() });
        });
        return BuildSettingsSnapshot();
    }

    private async Task<JsonNode> ClearDefaultRegionAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cur = appSettingsProvider.Get();
            appSettingsProvider.Save(cur with { DefaultRegion = null });
        });
        return BuildSettingsSnapshot();
    }

    private JsonObject OpenSystemUrl(string? urlOrKind)
    {
        var baseUpdate = appSettingsProvider.Get().EffectiveUpdateUrl;
        var repoRoot = baseUpdate.Contains("/releases", StringComparison.OrdinalIgnoreCase)
            ? baseUpdate[..baseUpdate.IndexOf("/releases", StringComparison.OrdinalIgnoreCase)]
            : baseUpdate;

        var target = urlOrKind switch
        {
            "releases" => baseUpdate,
            "repo" => repoRoot,
            "issues" => repoRoot.TrimEnd('/') + "/issues",
            "upstream" => repoRoot.Replace("Genlue/DeskCanvas", "creewick/uWidgets", StringComparison.OrdinalIgnoreCase),
            _ => urlOrKind,
        };
        if (string.IsNullOrWhiteSpace(target) || (!target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            return new JsonObject { ["opened"] = false };
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return new JsonObject { ["opened"] = true };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["opened"] = false, ["error"] = ex.Message };
        }
    }

    private static JsonArray GetRunningProcesses()
    {
        var arr = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in FocusWatchService.EnumerateWindowedProcesses())
        {
            if (string.IsNullOrWhiteSpace(proc.Name) || !seen.Add(proc.Name))
                continue;
            arr.Add(new JsonObject
            {
                ["name"] = proc.Name,
                ["title"] = proc.Title ?? string.Empty,
            });
        }
        return arr;
    }

    private JsonObject OpenSystemFolder(string? kind)
    {
        var folder = kind switch
        {
            "cache" => Const.CacheFolder,
            "profiles" => Const.ProfilesFolder,
            "widgets" => Const.WidgetsFolder,
            "spotlight" => appSettingsProvider.Get().EffectiveLauncher.EffectiveFolder,
            _ => Const.DataFolder,
        };

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
            return new JsonObject { ["opened"] = true, ["path"] = folder };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["opened"] = false, ["error"] = ex.Message };
        }
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderOpenDialog
    {
        [PreserveSig] int Show([In] IntPtr parent);
        void SetFileTypes([In] uint cFileTypes, [In] IntPtr rgFilterSpec);
        void SetFileTypeIndex([In] uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise([In] IntPtr pfde, out uint pdwCookie);
        void Unadvise([In] uint dwCookie);
        void SetOptions([In] uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder([In] IntPtr psi);
        void SetFolder([In] IntPtr psi);
        void GetFolder(out IntPtr ppsi);
        void GetCurrentSelection(out IntPtr ppsi);
        void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult([MarshalAs(UnmanagedType.Interface)] out IFolderShellItem ppsi);
        void AddPlace([In] IntPtr psi, int fdap);
        void SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close([MarshalAs(UnmanagedType.Error)] int hr);
        void SetClientGuid([In] ref Guid guid);
        void ClearClientData();
        void SetFilter([In] IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IFolderShellItem ppsi);
        void GetDisplayName([In] uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes([In] uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IFolderShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FolderOpenDialogCoClass { }

    private static Task<JsonObject> PickFolderAsync(string? title)
    {
        var tcs = new TaskCompletionSource<JsonObject>();
        var thread = new Thread(() =>
        {
            try
            {
                var dialog = (IFolderOpenDialog)new FolderOpenDialogCoClass();
                dialog.GetOptions(out uint options);
                const uint FOS_PICKFOLDERS = 0x00000020;
                const uint FOS_FORCEFILESYSTEM = 0x00000040;
                const uint FOS_PATHMUSTEXIST = 0x00000800;
                const uint SIGDN_FILESYSPATH = 0x80058000;
                dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                var hr = dialog.Show(IntPtr.Zero);
                if (hr == 0)
                {
                    dialog.GetResult(out var item);
                    if (item != null)
                    {
                        item.GetDisplayName(SIGDN_FILESYSPATH, out var selectedPath);
                        if (!string.IsNullOrWhiteSpace(selectedPath))
                        {
                            tcs.TrySetResult(new JsonObject { ["picked"] = true, ["path"] = selectedPath });
                            return;
                        }
                    }
                }
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "" });
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new JsonObject { ["picked"] = false, ["path"] = "", ["error"] = ex.Message });
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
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
