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

public sealed partial class GlassUiBridgeService
{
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
                if (kv.Key.StartsWith("__showDrive:", StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    var driveKey = kv.Key["__showDrive:".Length..].Trim().TrimEnd('\\', '/').ToUpperInvariant();
                    if (!string.IsNullOrEmpty(driveKey))
                    {
                        var show = true;
                        try { show = kv.Value.GetValue<bool>(); } catch { }
                        var hidden = new List<string>();
                        if (modelObj["HiddenDrives"] is JsonArray existingHidden)
                        {
                            foreach (var item in existingHidden)
                            {
                                var s = item?.GetValue<string>()?.Trim().TrimEnd('\\', '/').ToUpperInvariant();
                                if (!string.IsNullOrEmpty(s) && !hidden.Contains(s, StringComparer.OrdinalIgnoreCase))
                                    hidden.Add(s);
                            }
                        }
                        hidden.RemoveAll(s => string.Equals(s, driveKey, StringComparison.OrdinalIgnoreCase));
                        if (!show) hidden.Add(driveKey);
                        hidden.Sort(StringComparer.OrdinalIgnoreCase);
                        var nextArr = new JsonArray();
                        foreach (var s in hidden) nextArr.Add(s);
                        modelObj["HiddenDrives"] = nextArr;
                    }
                    continue;
                }
                if (string.Equals(kv.Key, "_placeSearch", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kv.Key, "_info", StringComparison.OrdinalIgnoreCase))
                {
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
                    var live = FindLiveWidgetWindow(instanceId);
                    if (live != null)
                    {
                        live.RemoveFromIpc();
                        break;
                    }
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
                    Dispatcher.UIThread.Post(AppShutdown.Request, DispatcherPriority.Background);
                    break;
            }
        });

        return new JsonObject { ["executed"] = action };
    }

}
