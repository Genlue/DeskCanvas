using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core.Models;

namespace DeskCanvas.Services;

/// <summary>
/// Rich, Chinese-localized, strictly-typed schema registry for all 31 DeskWidgets widgets.
/// Replaces raw JSON reflection so every widget settings panel renders exact Chinese labels,
/// proper GlassDesign controls (Switch / Segmented / Select / Slider / NumberField / ColorWell / Field),
/// conditional visibility, and zero read-only/computed property leakage.
/// </summary>
internal static partial class WidgetSettingsSchemaRegistry
{
    private sealed class SectionBuilder(string title)
    {
        public string Title { get; } = title;
        public JsonArray Fields { get; } = [];
    }

    private sealed class SchemaContext(JsonElement? settings)
    {
        public JsonElement? Raw { get; } = settings;
        public List<SectionBuilder> Sections { get; } = [];
        public string Title { get; set; } = "小组件";
        public string Category { get; set; } = "小组件";
        public bool HasNativeAdvanced { get; set; }
        public string? NativeAdvancedLabel { get; set; }

        public bool GetBool(string key, bool fallback = false)
        {
            if (Raw is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.True) return true;
                if (prop.ValueKind == JsonValueKind.False) return false;
            }
            return fallback;
        }

        public double GetDouble(string key, double fallback = 0)
        {
            if (Raw is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return d;
            }
            return fallback;
        }

        public int GetInt(string key, int fallback = 0) => (int)Math.Round(GetDouble(key, fallback));

        public string GetString(string key, string fallback = "")
        {
            if (Raw is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String) return prop.GetString() ?? fallback;
                if (prop.ValueKind == JsonValueKind.Number) return prop.GetRawText();
            }
            return fallback;
        }

        public SectionBuilder Section(string title)
        {
            var s = new SectionBuilder(title);
            Sections.Add(s);
            return s;
        }
    }

    private static JsonObject Field(
        string key,
        string label,
        string kind,
        JsonNode? value,
        string? hint = null,
        string? placeholder = null,
        double? min = null,
        double? max = null,
        double? step = null,
        string? unit = null,
        bool wireInt = false,
        params (string Value, string Label)[] options)
    {
        var obj = new JsonObject
        {
            ["key"] = key,
            ["label"] = label,
            ["kind"] = kind,
            ["value"] = value,
        };
        if (!string.IsNullOrEmpty(hint)) obj["hint"] = hint;
        if (!string.IsNullOrEmpty(placeholder)) obj["placeholder"] = placeholder;
        if (min.HasValue) obj["min"] = min.Value;
        if (max.HasValue) obj["max"] = max.Value;
        if (step.HasValue) obj["step"] = step.Value;
        if (!string.IsNullOrEmpty(unit)) obj["unit"] = unit;
        if (wireInt) obj["wireInt"] = true;
        if (options.Length > 0)
        {
            var arr = new JsonArray();
            foreach (var (v, l) in options)
                arr.Add(new JsonObject { ["value"] = v, ["label"] = l });
            obj["options"] = arr;
        }
        return obj;
    }

    private static string NormalizeEnum(SchemaContext c, string key, string fallback, params (string Num, string Name)[] map)
    {
        var raw = c.GetString(key, fallback);
        foreach (var (num, name) in map)
        {
            if (string.Equals(raw, num, StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, name, StringComparison.OrdinalIgnoreCase))
            {
                return num;
            }
        }
        return fallback;
    }

    private static (int Columns, int Rows) ResolveGridSpan(WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        if (currentSpan is { } s)
            return (Math.Clamp(s.Columns, 1, 12), Math.Clamp(s.Rows, 1, 12));
        int cols = widget.Width > 24 ? (int)Math.Round(widget.Width / 100.0) : (widget.Width > 0 ? widget.Width : 2);
        int rows = widget.Height > 24 ? (int)Math.Round(widget.Height / 100.0) : (widget.Height > 0 ? widget.Height : 2);
        return (Math.Clamp(cols, 1, 12), Math.Clamp(rows, 1, 12));
    }

    public static JsonObject Build(WidgetLayout widget, (int Columns, int Rows)? currentSpan = null)
    {
        var ctx = new SchemaContext(widget.Settings);
        var sub = (widget.SubType ?? string.Empty).Trim();
        var subLower = sub.ToLowerInvariant();
        var asmLower = (widget.Type ?? string.Empty).Trim().ToLowerInvariant();

        if (subLower.Contains("weather") || subLower.Contains("sunrisesunset") || subLower.Contains("moonphase"))
            BuildWeather(ctx, subLower);
        else if (subLower.Contains("worldclock"))
            BuildWorldClock(ctx);
        else if (subLower.Contains("clock"))
            BuildClock(ctx, subLower);
        else if (subLower.Contains("calendar"))
            BuildCalendar(ctx, subLower);
        else if (subLower.Contains("timeprogress") || subLower.Contains("progress"))
            BuildTimeProgress(ctx);
        else if (subLower.Contains("notes") || subLower.Contains("note"))
            BuildNotes(ctx, subLower);
        else if (subLower.Contains("reminders"))
            BuildReminders(ctx);
        else if (subLower.Contains("timetable") || asmLower.Contains("timetable"))
            BuildTimetable(ctx);
        else if (subLower.Contains("batteries") || asmLower.Contains("batteries"))
            BuildBatteries(ctx);
        else if (subLower.Contains("multidashboard"))
            BuildMultiDashboard(ctx);
        else if (subLower.Contains("storage"))
            BuildStorage(ctx);
        else if (subLower.Contains("controlcenter"))
            BuildControlCenter(ctx, widget);
        else if (subLower.Contains("music"))
            BuildMusic(ctx);
        else if (subLower.Contains("clipboard"))
            BuildClipboard(ctx);
        else if (subLower.Contains("bigfolder"))
            BuildBigFolder(ctx, widget, currentSpan);
        else if (subLower.Contains("folder"))
            BuildFolder(ctx, widget, currentSpan);
        else if (subLower.Contains("translator"))
            BuildTranslator(ctx);
        else if (subLower.Contains("calculator"))
            BuildCalculator(ctx);
        else if (subLower.Contains("photo"))
            BuildPhoto(ctx);
        else if (subLower.Contains("map"))
            BuildMap(ctx);
        else if (subLower.Contains("hitokoto"))
            BuildHitokoto(ctx);
        else
            BuildFallback(ctx, sub);

        var sectionsArr = new JsonArray();
        foreach (var sec in ctx.Sections)
        {
            if (sec.Fields.Count == 0) continue;
            sectionsArr.Add(new JsonObject
            {
                ["title"] = sec.Title,
                ["fields"] = sec.Fields,
            });
        }

        return new JsonObject
        {
            ["found"] = true,
            ["instanceId"] = widget.InstanceId.ToString(),
            ["type"] = widget.SubType,
            ["assembly"] = widget.Type,
            ["title"] = ctx.Title,
            ["category"] = ctx.Category,
            ["width"] = widget.Width,
            ["height"] = widget.Height,
            ["hasNativeAdvanced"] = ctx.HasNativeAdvanced,
            ["nativeAdvancedLabel"] = ctx.NativeAdvancedLabel ?? "打开高级编辑器…",
            ["sections"] = sectionsArr,
        };
    }

    private static void BuildFallback(SchemaContext c, string sub)
    {
        c.Title = string.IsNullOrWhiteSpace(sub) ? "小组件设置" : sub;
        c.HasNativeAdvanced = false;

        if (c.Raw is not { ValueKind: JsonValueKind.Object } elem) return;
        var sec = c.Section("基础属性");
        foreach (var prop in elem.EnumerateObject())
        {
            if (prop.Name.StartsWith("Effective", StringComparison.OrdinalIgnoreCase)
                || prop.Name.StartsWith("Safe", StringComparison.OrdinalIgnoreCase)
                || prop.Name.StartsWith("Clamped", StringComparison.OrdinalIgnoreCase)
                || prop.Name.EndsWith("Count", StringComparison.OrdinalIgnoreCase)
                || prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.Null)
                continue;

            var (kind, valNode) = prop.Value.ValueKind switch
            {
                JsonValueKind.True or JsonValueKind.False => ("switch", JsonValue.Create(prop.Value.GetBoolean())),
                JsonValueKind.Number => ("number", JsonValue.Create(prop.Value.GetDouble())),
                JsonValueKind.String => (prop.Name.Contains("Color", StringComparison.OrdinalIgnoreCase) ? "color" : "text", JsonValue.Create(prop.Value.GetString())),
                _ => ("text", JsonValue.Create(prop.Value.GetRawText())),
            };
            sec.Fields.Add(Field(prop.Name, prop.Name, kind, valNode));
        }
    }
}
