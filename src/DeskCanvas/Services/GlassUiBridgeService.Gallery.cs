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
            // Refresh() is debounced around display changes: it keeps the previous
            // Attached snapshot while the topology settles. Placing against that
            // snapshot put the card on a screen that no longer exists (e.g. a remote
            // tool's virtual display) — the save "succeeded", the widget was hidden by
            // the topology guard and then closed on reconciliation. Refuse instead of
            // reporting a phantom success.
            if (displayMonitor.IsTopologyChanging)
            {
                outcome = new JsonObject { ["placed"] = false, ["error"] = "显示器正在切换，请稍后重试" };
                return;
            }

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

            var live = FindLiveWidgetWindow(instanceId);
            if (live != null)
            {
                try { live.Close(); } catch { }
            }

            var nextSourceList = new List<WidgetLayout>(sourceScreen.Layout);
            nextSourceList.RemoveAt(idx);
            var removedLayout = layoutProvider.Get()
                .UpsertScreen(sourceScreen with { Layout = nextSourceList });
            layoutProvider.Save(removedLayout);

            // Compute a valid target cell on the destination screen via GridMetrics.
            var area = attached.Screen.WorkingArea;
            var settings = appSettingsProvider.Get();
            var grid = targetScreen.Grid ?? settings.Grid ?? GridSettings.Default;
            var frame = GridMetrics.FrameFor(grid, area.X, area.Y, area.Width, area.Height, attached.Screen.Scaling);
            var cols = Math.Max(1, (int)Math.Round(widget.Width * frame.Scaling / Math.Max(1.0, frame.Cell)));
            var rows = Math.Max(1, (int)Math.Round(widget.Height * frame.Scaling / Math.Max(1.0, frame.Cell)));
            var relativeTarget = targetScreen.Key == null
                ? targetScreen.Layout.Select(item => item with { X = item.X - area.X, Y = item.Y - area.Y }).ToList()
                : targetScreen.Layout;
            var (col, row) = GridMetrics.FindFirstFitCell(relativeTarget, frame, cols, rows);
            if (col < 0) { col = 0; row = 0; }
            var targetX = frame.GridX + col * frame.Cell;
            var targetY = frame.GridY + row * frame.Cell;
            if (targetScreen.Key == null)
            {
                targetX += area.X;
                targetY += area.Y;
            }

            var placedWidget = widget with { X = targetX, Y = targetY };
            var newWindow = widgetFactory.Add(targetScreen, placedWidget);
            newWindow.Show();
            (newWindow as Views.Widget)?.PlayPlacementEntrance();
            moved = true;
        });

        return new JsonObject { ["moved"] = moved };
    }

}
