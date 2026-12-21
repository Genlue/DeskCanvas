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

    private static readonly (string Id, string Name, double Lat, double Lon, int Zoom, string Subtitle)[] MapPlacePresets =
    [
        ("beijing", "北京 · 故宫博物院", 39.9163, 116.3972, 15, "北京市东城区景山前街4号"),
        ("shanghai", "上海 · 外滩观景台", 31.2397, 121.4998, 15, "上海市黄浦区中山东一路"),
        ("guangzhou", "广州 · 广州塔", 23.1065, 113.3245, 15, "广州市海珠区阅江西路222号"),
        ("shenzhen", "深圳 · 市民中心", 22.5431, 114.0579, 15, "深圳市福田区福中三路"),
        ("hangzhou", "杭州 · 西湖断桥残雪", 30.2588, 120.1510, 14, "杭州市西湖区白堤东端"),
        ("chengdu", "成都 · 春熙路太古里", 30.6558, 104.0818, 15, "成都市锦江区中纱帽街8号"),
        ("hongkong", "香港 · 维多利亚港", 22.2933, 114.1717, 14, "香港九龙尖沙咀海滨长廊"),
        ("tokyo", "东京 · 东京铁塔", 35.6586, 139.7454, 15, "东京都港区芝公园4-2-8"),
        ("london", "伦敦 · 大本钟", 51.5007, -0.1246, 15, "Westminster, London SW1A 0AA"),
        ("newyork", "纽约 · 时代广场", 40.7580, -73.9855, 15, "Manhattan, NY 10036"),
        ("paris", "巴黎 · 埃菲尔铁塔", 48.8584, 2.2945, 15, "Champ de Mars, 75007 Paris"),
    ];

    private static void ApplyMapPlacePreset(JsonObject modelObj, string presetId)
    {
        var preset = MapPlacePresets.FirstOrDefault(p => string.Equals(p.Id, presetId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(preset.Id)) return;

        modelObj["Latitude"] = preset.Lat;
        modelObj["Longitude"] = preset.Lon;
        modelObj["Zoom"] = preset.Zoom;
        modelObj["LocationName"] = preset.Name;
        modelObj["LocationSubtitle"] = preset.Subtitle;
    }

    private static readonly (string Name, string Short, string Tz)[] FallbackWorldClockCities =
    [
        ("库比蒂诺", "CUP", "Pacific Standard Time"),
        ("东京", "东京", "Tokyo Standard Time"),
        ("悉尼", "悉尼", "AUS Eastern Standard Time"),
        ("巴黎", "巴黎", "Romance Standard Time"),
    ];

    private static List<(string Name, string Short, string Tz)> ReadEffectiveWorldCities(JsonObject modelObj)
    {
        var list = new List<(string Name, string Short, string Tz)>();

        if (modelObj["Cities"] is JsonArray cities)
        {
            foreach (var node in cities.OfType<JsonObject>())
            {
                var tz = ReadJsonStringProp(node, "TimeZoneId", "timeZoneId", "IanaTimeZone", "ianaTimeZone");
                if (string.IsNullOrWhiteSpace(tz)) continue;
                var name = ReadJsonStringProp(node, "DisplayName", "displayName", "CityName", "cityName");
                var shortName = ReadJsonStringProp(node, "ShortCode", "shortCode", "ShortName", "shortName");
                if (string.IsNullOrWhiteSpace(name)) name = !string.IsNullOrWhiteSpace(shortName) ? shortName : tz;
                if (string.IsNullOrWhiteSpace(shortName)) shortName = name;
                list.Add((name.Trim(), shortName.Trim(), tz.Trim()));
            }
        }

        if (list.Count > 0) return list;

        try
        {
            var clockStatePath = Path.Combine(Const.ActiveProfileFolder, "clock_state.json");
            if (File.Exists(clockStatePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(clockStatePath));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("worldCities", out var arr)
                    && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var tz = TryGetJsonString(item, "ianaTimeZone") ?? TryGetJsonString(item, "timeZoneId");
                        if (string.IsNullOrWhiteSpace(tz)) continue;
                        var name = TryGetJsonString(item, "cityName") ?? TryGetJsonString(item, "displayName");
                        var shortName = TryGetJsonString(item, "shortName") ?? TryGetJsonString(item, "shortCode");
                        if (string.IsNullOrWhiteSpace(name)) name = !string.IsNullOrWhiteSpace(shortName) ? shortName : tz;
                        if (string.IsNullOrWhiteSpace(shortName)) shortName = name;
                        list.Add((name.Trim(), shortName.Trim(), tz.Trim()));
                        if (list.Count >= 4) break;
                    }
                }
            }
        }
        catch { }

        if (list.Count > 0) return list;

        list.AddRange(FallbackWorldClockCities);
        return list;
    }

    private static string? ReadJsonStringProp(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetPropertyValue(name, out var node) && node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        return null;
    }

    private static string? TryGetJsonString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static void ApplyWorldClockCitySlot(JsonObject modelObj, int slotIndex, string encodedCity)
    {
        if (slotIndex < 0 || slotIndex > 7) return;

        var effective = ReadEffectiveWorldCities(modelObj);
        var slots = new (string Name, string Short, string Tz)?[Math.Max(4, slotIndex + 1)];
        for (var i = 0; i < effective.Count && i < slots.Length; i++)
            slots[i] = effective[i];

        (string Name, string Short, string Tz)? next = null;
        if (!string.IsNullOrWhiteSpace(encodedCity))
        {
            try
            {
                var parts = JsonSerializer.Deserialize<string[]>(encodedCity);
                if (parts is { Length: >= 3 } && !string.IsNullOrWhiteSpace(parts[2]))
                {
                    var name = string.IsNullOrWhiteSpace(parts[0]) ? parts[2].Trim() : parts[0].Trim();
                    var shortName = string.IsNullOrWhiteSpace(parts[1]) ? name : parts[1].Trim();
                    next = (name, shortName, parts[2].Trim());
                }
            }
            catch
            {
                // Ignore malformed slot payload.
            }
        }

        slots[slotIndex] = next;

        var arr = new JsonArray();
        foreach (var slot in slots)
        {
            if (slot is not { } city) continue;
            arr.Add(new JsonObject
            {
                ["DisplayName"] = city.Name,
                ["ShortCode"] = city.Short,
                ["TimeZoneId"] = city.Tz,
            });
        }
        modelObj["Cities"] = arr;
    }

    private async Task<JsonNode> ExecuteWidgetActionAsync(JsonObject? @params)
    {
        var instanceId = @params?["instanceId"]?.GetValue<string>();
        var action = @params?["action"]?.GetValue<string>() ?? string.Empty;
        var args = @params?["args"] as JsonObject;

        var tcs = new TaskCompletionSource<(bool Ok, string? Result)>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var live = FindLiveWidgetWindow(instanceId);
                if (live == null)
                {
                    tcs.TrySetResult((false, null));
                    return;
                }
                var result = await live.ExecuteWidgetActionAsync(action, args).ConfigureAwait(true);
                tcs.TrySetResult((true, result));
            }
            catch (Exception ex)
            {
                tcs.TrySetResult((false, ex.Message));
            }
        });

        var (ok, result) = await tcs.Task.ConfigureAwait(false);
        return new JsonObject
        {
            ["ok"] = ok,
            ["result"] = result,
        };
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
            var touchedCustomProgressColors = false;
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
                if (kv.Key.StartsWith("__worldCitySlot:", StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    if (int.TryParse(kv.Key["__worldCitySlot:".Length..], out var slotIndex))
                    {
                        ApplyWorldClockCitySlot(modelObj, slotIndex, kv.Value?.GetValue<string>() ?? string.Empty);
                    }
                    continue;
                }
                if (string.Equals(kv.Key, "_preset", StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    ApplyMapPlacePreset(modelObj, kv.Value?.GetValue<string>() ?? string.Empty);
                    continue;
                }
                if (string.Equals(kv.Key, "PassedColorHex", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kv.Key, "CurrentColorHex", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kv.Key, "RemainingColorHex", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(kv.Key, "RemainingOpacityPercent", StringComparison.OrdinalIgnoreCase))
                {
                    touchedCustomProgressColors = true;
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
                if (kv.Key.StartsWith("_", StringComparison.OrdinalIgnoreCase))
                {
                    // UI-only pseudo fields (_placeSearch, _info, _preset, __folderItems, __photoLibrary, ...)
                    // never belong in the persisted widget settings JSON.
                    continue;
                }
                modelObj[kv.Key] = kv.Value?.DeepClone();
            }

            if (touchedCustomProgressColors && !fields.ContainsKey("ColorTheme"))
            {
                modelObj["ColorTheme"] = 6;
                modelObj["UseCustomRemainingColor"] = true;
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
