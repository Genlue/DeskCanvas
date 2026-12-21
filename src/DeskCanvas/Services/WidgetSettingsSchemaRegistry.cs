using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services;

/// <summary>
/// Rich, Chinese-localized, strictly-typed schema registry for ALL 37 DeskCanvas widgets.
/// Replaces raw JSON reflection so every widget settings panel renders exact Chinese labels,
/// proper GlassDesign controls (Switch / Segmented / Select / Slider / NumberField / ColorWell / Field),
/// conditional visibility, and zero read-only/computed property leakage.
/// </summary>
internal static class WidgetSettingsSchemaRegistry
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

    private static (string Value, string Label)[] TimeZoneOptions() =>
    [
        ("", "跟随系统本地时区"),
        ("China Standard Time", "北京 / 上海 / 成都 (UTC+8)"),
        ("Tokyo Standard Time", "东京 (UTC+9)"),
        ("Korea Standard Time", "首尔 (UTC+9)"),
        ("Singapore Standard Time", "新加坡 (UTC+8)"),
        ("UTC", "世界协调时 (UTC+0)"),
        ("GMT Standard Time", "伦敦 (UTC+0/+1)"),
        ("W. Europe Standard Time", "柏林 / 巴黎 (UTC+1/+2)"),
        ("Eastern Standard Time", "纽约 (UTC-5/-4)"),
        ("Pacific Standard Time", "洛杉矶 / 旧金山 (UTC-8/-7)"),
        ("AUS Eastern Standard Time", "悉尼 (UTC+10/+11)"),
    ];

    private static (string Value, string Label)[] DayOfWeekOptions() =>
    [
        ("1", "周一"),
        ("0", "周日"),
        ("6", "周六"),
        ("2", "周二"),
        ("3", "周三"),
        ("4", "周四"),
        ("5", "周五"),
    ];

    private static string NormalizeDayOfWeek(SchemaContext c, string key, string fallback = "1")
    {
        var raw = c.GetString(key, fallback);
        return raw.ToLowerInvariant() switch
        {
            "sunday" or "0" => "0",
            "monday" or "1" => "1",
            "tuesday" or "2" => "2",
            "wednesday" or "3" => "3",
            "thursday" or "4" => "4",
            "friday" or "5" => "5",
            "saturday" or "6" => "6",
            _ => fallback,
        };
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

    public static JsonObject Build(WidgetLayout widget, (int Columns, int Rows)? currentSpan = null)
    {
        var ctx = new SchemaContext(widget.Settings);
        var sub = (widget.SubType ?? string.Empty).Trim();
        var asm = (widget.Type ?? string.Empty).Trim();
        var subLower = sub.ToLowerInvariant();
        var asmLower = asm.ToLowerInvariant();

        // Dispatch to exact widget schema builder
        if (subLower is "analogi" or "analogii" or "analogiii" or "analogiv")
            BuildAnalogClock(ctx, subLower);
        else if (subLower is "digital" or "digitalclock")
            BuildDigitalClock(ctx);
        else if (subLower is "flip" or "flipclock")
            BuildFlipClock(ctx);
        else if (subLower is "frameless" or "framelessdigital" or "framelessclock")
            BuildFramelessClock(ctx);
        else if (subLower is "tickclock" or "tickdial" || asmLower.Contains("tickclock"))
            BuildTickClock(ctx);
        else if (subLower is "date" || (asmLower.Contains("calendar") && subLower.Contains("date")))
            BuildDateWidget(ctx);
        else if (subLower is "month" or "monthcalendar" || (asmLower.Contains("calendar") && subLower.Contains("month")))
            BuildMonthCalendar(ctx);
        else if (subLower.Contains("weather") || subLower.Contains("sunrisesunset") || subLower.Contains("moonphase"))
            BuildMacOSWeather(ctx, subLower);
        else if (subLower.Contains("worldclock"))
            BuildMacOSWorldClock(ctx);
        else if (subLower.Contains("clock"))
            BuildMacOSClock(ctx, subLower);
        else if (subLower.Contains("calendar"))
            BuildMacOSCalendar(ctx, subLower);
        else if (subLower.Contains("notes") || subLower.Contains("note"))
            BuildMacOSNotes(ctx, subLower);
        else if (subLower.Contains("reminders"))
            BuildMacOSReminders(ctx);
        else if (asmLower.Contains("batteries") || subLower.Contains("batteries"))
            BuildBatteries(ctx);
        else if (subLower.Contains("multidashboard"))
            BuildMacOSMultiDashboard(ctx);
        else if (subLower.Contains("storage"))
            BuildMacOSStorage(ctx);
        else if (subLower.Contains("controlcenter"))
            BuildMacOSControlCenter(ctx, widget);
        else if (subLower.Contains("timeprogress"))
            BuildMacOSTimeProgress(ctx);
        else if (subLower.Contains("music"))
            BuildMacOSMusic(ctx);
        else if (subLower.Contains("clipboard"))
            BuildMacOSClipboard(ctx);
        else if (subLower.Contains("bigfolder"))
            BuildMacOSBigFolder(ctx, widget, currentSpan);
        else if (subLower.Contains("folder"))
            BuildMacOSFolder(ctx, widget, currentSpan);
        else if (subLower.Contains("translator"))
            BuildMacOSTranslator(ctx);
        else if (subLower.Contains("calculator"))
            BuildMacOSCalculator(ctx);
        else if (subLower.Contains("photo"))
            BuildMacOSPhoto(ctx);
        else if (subLower.Contains("map"))
            BuildMacOSMap(ctx);
        else if (subLower.Contains("hitokoto"))
            BuildMacOSHitokoto(ctx);
        else if (subLower.Contains("singlemetric"))
            BuildSingleMetric(ctx);
        else if (subLower.Contains("multidashboard"))
            BuildMultiDashboard(ctx);
        else if (asmLower.Contains("storage") || subLower.Contains("storage"))
            BuildStorage(ctx);
        else if (subLower.Contains("singlecontrol"))
            BuildSingleControl(ctx);
        else if (asmLower.Contains("controlcenter") || subLower.Contains("controlcenter"))
            BuildControlCenter(ctx, widget);
        else if (asmLower.Contains("pomodoro") || subLower.Contains("pomodoro"))
            BuildPomodoro(ctx);
        else if (asmLower.Contains("reminders") || subLower is "list")
            BuildReminders(ctx);
        else if (asmLower.Contains("notes") || subLower is "note")
            BuildNote(ctx);
        else if (asmLower.Contains("countdown") || subLower.Contains("countdown"))
            BuildCountdown(ctx);
        else if (asmLower.Contains("habits") || subLower.Contains("habits"))
            BuildHabits(ctx);
        else if (asmLower.Contains("progress") || subLower.Contains("progress"))
            BuildProgress(ctx);
        else if (asmLower.Contains("timetable") || subLower.Contains("timetable"))
            BuildTimetable(ctx);
        else if (subLower is "bigfolder")
            BuildBigFolder(ctx);
        else if (subLower is "singlefile")
            BuildSingleFile(ctx);
        else if (subLower is "singlelink")
            BuildSingleLink(ctx);
        else if (subLower is "folder" || asmLower.Contains("folders"))
            BuildFolder(ctx);
        else if (asmLower.Contains("search") || subLower.Contains("search"))
            BuildSearch(ctx);
        else if (asmLower.Contains("shortcuts") || subLower.Contains("shortcuts"))
            BuildShortcuts(ctx);
        else if (asmLower.Contains("music") || subLower.Contains("music"))
            BuildMusic(ctx);
        else if (asmLower.Contains("picture") || subLower.Contains("picture"))
            BuildPicture(ctx);
        else if (asmLower.Contains("map") || subLower.Contains("map"))
            BuildMap(ctx);
        else if (asmLower.Contains("hitokoto") || subLower.Contains("hitokoto"))
            BuildHitokoto(ctx);
        else if (asmLower.Contains("audiovisualizer") || subLower.Contains("audiovisualizer"))
            BuildAudioVisualizer(ctx);
        else if (subLower.Contains("calculator"))
            BuildCalculator(ctx);
        else if (subLower.Contains("clipboard"))
            BuildClipboard(ctx);
        else if (subLower.Contains("translator"))
            BuildTranslator(ctx);
        else if (asmLower.Contains("aggregate") || subLower.Contains("aggregate"))
            BuildAggregate(ctx);
        else if (asmLower.Contains("stack") || subLower.Contains("stack"))
            BuildWidgetStack(ctx);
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

    // ==================== ClockCalendar ====================

    private static void BuildAnalogClock(SchemaContext c, string subLower)
    {
        c.Category = "时钟与日历";
        c.Title = subLower switch
        {
            "analogi" => "指针时钟 · 表盘-1",
            "analogii" => "指针时钟 · 表盘-2",
            "analogiii" => "指针时钟 · 表盘-3",
            "analogiv" => "指针时钟 · 表盘-4",
            _ => "指针时钟",
        };

        var display = c.Section("表盘显示");
        display.Fields.Add(Field("ShowSeconds", "显示秒针", "switch", JsonValue.Create(c.GetBool("ShowSeconds", false))));
        if (subLower is "analogii" or "analogiii" or "analogiv")
        {
            display.Fields.Add(Field("ShowDate", "显示日期", "switch", JsonValue.Create(c.GetBool("ShowDate", false))));
        }
        if (subLower is "analogii")
        {
            display.Fields.Add(Field("Use24Hours", "24 小时制", "switch", JsonValue.Create(c.GetBool("Use24Hours", false))));
        }

        var tz = c.Section("时区");
        tz.Fields.Add(Field("TimeZoneId", "显示时区", "select",
            JsonValue.Create(c.GetString("TimeZoneId", "")),
            hint: "留空即自动跟随系统本地时区",
            options: TimeZoneOptions()));
    }

    private static void BuildDigitalClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "数字时钟";
        var display = c.Section("时间显示");
        display.Fields.Add(Field("Use24Hours", "24 小时制", "switch", JsonValue.Create(c.GetBool("Use24Hours", true))));
        display.Fields.Add(Field("ShowSeconds", "显示秒数", "switch", JsonValue.Create(c.GetBool("ShowSeconds", false))));
        display.Fields.Add(Field("ShowDate", "显示日期", "switch", JsonValue.Create(c.GetBool("ShowDate", true))));
        var tz = c.Section("时区");
        tz.Fields.Add(Field("TimeZoneId", "显示时区", "select",
            JsonValue.Create(c.GetString("TimeZoneId", "")),
            options: TimeZoneOptions()));
    }

    private static void BuildFlipClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "翻页时钟";
        var display = c.Section("翻页显示");
        display.Fields.Add(Field("Use24Hours", "24 小时制", "switch", JsonValue.Create(c.GetBool("Use24Hours", false))));
        var showSec = c.GetBool("ShowSeconds", false);
        display.Fields.Add(Field("ShowSeconds", "显示秒数", "switch", JsonValue.Create(showSec)));
        if (showSec)
        {
            var secStyle = NormalizeEnum(c, "SecondsStyle", "0", ("0", "FlipCard"), ("1", "Badge"));
            display.Fields.Add(Field("SecondsStyle", "秒数样式", "segmented", JsonValue.Create(secStyle),
                wireInt: true,
                options: [("0", "独立翻页卡片"), ("1", "右下角标")]));
        }
        var showDate = c.GetBool("ShowDate", true);
        display.Fields.Add(Field("ShowDate", "显示日期与星期", "switch", JsonValue.Create(showDate)));
        if (showDate)
        {
            var pos = NormalizeEnum(c, "DatePosition", "0", ("0", "TopBar"), ("1", "BottomBar"), ("2", "CardOverlay"));
            display.Fields.Add(Field("DatePosition", "日期位置", "segmented", JsonValue.Create(pos),
                wireInt: true,
                options: [("0", "顶部栏"), ("1", "底部栏"), ("2", "卡片角标")]));
        }
        var tz = c.Section("时区");
        tz.Fields.Add(Field("TimeZoneId", "显示时区", "select",
            JsonValue.Create(c.GetString("TimeZoneId", "")),
            options: TimeZoneOptions()));
    }

    private static void BuildFramelessClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "无边框数字时钟";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "打开字体预览选择器…";

        var display = c.Section("时间与排版");
        display.Fields.Add(Field("Use24Hours", "24 小时制", "switch", JsonValue.Create(c.GetBool("Use24Hours", true))));
        display.Fields.Add(Field("ShowSeconds", "显示秒数", "switch", JsonValue.Create(c.GetBool("ShowSeconds", false))));
        display.Fields.Add(Field("FixedWidthDigits", "等宽数字", "switch", JsonValue.Create(c.GetBool("FixedWidthDigits", false)),
            hint: "防止秒数或分钟跳变时数字左右抖动"));
        display.Fields.Add(Field("StretchFill", "铺满卡片区域", "switch", JsonValue.Create(c.GetBool("StretchFill", true))));
        display.Fields.Add(Field("UseSystemFont", "跟随系统字体", "switch", JsonValue.Create(c.GetBool("UseSystemFont", false))));
        if (!c.GetBool("UseSystemFont", false))
        {
            display.Fields.Add(Field("FontFamily", "字体名称", "text", JsonValue.Create(c.GetString("FontFamily", "")),
                placeholder: "例如 Segoe UI Variable、Inter、DIN Alternate"));
        }
        display.Fields.Add(Field("FontWeight", "字重", "slider", JsonValue.Create(c.GetDouble("FontWeight", 700)),
            min: 100, max: 900, step: 100, wireInt: true));

        var mat = c.Section("液态玻璃字形");
        mat.Fields.Add(Field("LiquidGlassOpacity", "液态玻璃字形不透明度", "slider",
            JsonValue.Create(c.GetDouble("LiquidGlassOpacity", 100)), min: 10, max: 100, step: 1, unit: "%"));

        var tz = c.Section("时区");
        tz.Fields.Add(Field("TimeZoneId", "显示时区", "select",
            JsonValue.Create(c.GetString("TimeZoneId", "")),
            options: TimeZoneOptions()));
    }

    private static void BuildTickClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "刻度时钟";
        var sec = c.Section("显示内容");
        sec.Fields.Add(Field("Use24Hour", "24 小时制", "switch", JsonValue.Create(c.GetBool("Use24Hour", true))));
        sec.Fields.Add(Field("ShowWeekday", "显示星期", "switch", JsonValue.Create(c.GetBool("ShowWeekday", true))));
        sec.Fields.Add(Field("ShowDate", "显示日期", "switch", JsonValue.Create(c.GetBool("ShowDate", true))));
    }

    private static void BuildDateWidget(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "日期";
        var sec = c.Section("显示内容");
        sec.Fields.Add(Field("ShowLunar", "显示农历日期", "switch", JsonValue.Create(c.GetBool("ShowLunar", true)),
            hint: "关闭后隐藏农历列并将公历日期居中显示"));
    }

    private static void BuildMonthCalendar(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "月历";
        var sec = c.Section("日历布局与今日高亮");
        sec.Fields.Add(Field("FirstDayOfWeek", "每周起始日", "select",
            JsonValue.Create(NormalizeDayOfWeek(c, "FirstDayOfWeek", "1")),
            wireInt: true,
            options: DayOfWeekOptions()));
        sec.Fields.Add(Field("HollowTodayNumber", "今日数字镂空显示", "switch",
            JsonValue.Create(c.GetBool("HollowTodayNumber", true)),
            hint: "将今日数字从高亮圆点中镂空，在液态玻璃下通透清晰"));
    }

    // ==================== Weather ====================

    private static void BuildWeather(SchemaContext c, string subLower)
    {
        c.Category = "天气";
        c.Title = subLower.Contains("fourday") ? "四日天气预报" : "天气预报";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "搜索并切换城市…";

        var sec = c.Section("城市与温度单位");
        sec.Fields.Add(Field("Name", "城市名称", "text", JsonValue.Create(c.GetString("Name", "北京")),
            hint: "如需自动匹配经纬度，请点击右上角「搜索并切换城市…」",
            placeholder: "输入城市名称"));
        var unit = c.GetString("TemperatureUnit", "celsius").ToLowerInvariant();
        if (unit != "fahrenheit") unit = "celsius";
        sec.Fields.Add(Field("TemperatureUnit", "温度单位", "segmented", JsonValue.Create(unit),
            options: [("celsius", "摄氏度 (°C)"), ("fahrenheit", "华氏度 (°F)")]));
        sec.Fields.Add(Field("Latitude", "纬度", "number", JsonValue.Create(c.GetDouble("Latitude", 39.9042)),
            min: -90, max: 90, step: 0.01));
        sec.Fields.Add(Field("Longitude", "经度", "number", JsonValue.Create(c.GetDouble("Longitude", 116.4074)),
            min: -180, max: 180, step: 0.01));
    }

    // ==================== SystemStatus ====================

    private static void BuildBatteries(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "电池电量";
        c.HasNativeAdvanced = false;

        var sec = c.Section("电量显示");
        sec.Fields.Add(Field("ShowPeripherals", "显示蓝牙外设电量", "switch", JsonValue.Create(c.GetBool("ShowPeripherals", true))));
        sec.Fields.Add(Field("ShowPercentageInSmallSingle", "小尺寸单设备显示大号百分比", "switch", JsonValue.Create(c.GetBool("ShowPercentageInSmallSingle", true))));
    }

    private static void BuildSingleMetric(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "单项系统监控";
        var metric = NormalizeEnum(c, "Metric", "0",
            ("0", "CpuUsage"), ("1", "RamUsage"), ("2", "DiskUsage"),
            ("3", "NetworkUsage"), ("4", "GpuUsage"), ("5", "BatteryLevel"));
        var sec = c.Section("监控指标");
        sec.Fields.Add(Field("Metric", "显示指标", "select", JsonValue.Create(metric),
            wireInt: true,
            options:
            [
                ("0", "CPU 占用率"),
                ("1", "内存占用率"),
                ("2", "磁盘读写占用"),
                ("3", "网络吞吐"),
                ("4", "GPU 占用率"),
                ("5", "电池电量"),
            ]));
    }

    private static void BuildMultiDashboard(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "全能系统看板";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "配置监控指标组合…";
    }

    private static void BuildStorage(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "存储空间";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理隐藏的磁盘分区…";

        var sec = c.Section("外观与格式");
        var disp = NormalizeEnum(c, "DisplayMode", "0", ("0", "ProgressBarList"), ("1", "RingDashboard"));
        sec.Fields.Add(Field("DisplayMode", "显示样式", "segmented", JsonValue.Create(disp),
            wireInt: true,
            options: [("0", "进度条列表"), ("1", "环形仪表盘")]));
        var fmt = NormalizeEnum(c, "TextFormat", "0", ("0", "FreeSpace"), ("1", "UsedAndTotal"), ("2", "Percentage"));
        sec.Fields.Add(Field("TextFormat", "容量文案格式", "segmented", JsonValue.Create(fmt),
            wireInt: true,
            options: [("0", "剩余空间"), ("1", "已用 / 总量"), ("2", "占用百分比")]));
        sec.Fields.Add(Field("ShowHeader", "显示顶部标题栏", "switch", JsonValue.Create(c.GetBool("ShowHeader", true))));
        sec.Fields.Add(Field("UseWarningColors", "低空间警示色", "switch", JsonValue.Create(c.GetBool("UseWarningColors", true))));

        var drives = c.Section("磁盘范围与交互");
        drives.Fields.Add(Field("ShowRemovableDrives", "显示可移动磁盘 (U 盘等)", "switch", JsonValue.Create(c.GetBool("ShowRemovableDrives", true))));
        drives.Fields.Add(Field("ShowNetworkDrives", "显示网络映射驱动器", "switch", JsonValue.Create(c.GetBool("ShowNetworkDrives", false))));
        drives.Fields.Add(Field("DoubleClickToOpen", "双击磁盘在资源管理器中打开", "switch", JsonValue.Create(c.GetBool("DoubleClickToOpen", true))));
    }

    private static void BuildSingleControl(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "单项控制中心";
        var itemType = NormalizeEnum(c, "ItemType", "0",
            ("0", "Volume"), ("1", "Brightness"), ("2", "Wifi"), ("3", "Bluetooth"), ("4", "Media"), ("5", "Power"));
        var sec = c.Section("控制项");
        sec.Fields.Add(Field("ItemType", "控制功能", "select", JsonValue.Create(itemType),
            wireInt: true,
            options:
            [
                ("0", "系统音量"),
                ("1", "屏幕亮度"),
                ("2", "Wi-Fi 开关"),
                ("3", "蓝牙开关"),
                ("4", "媒体控制"),
                ("5", "电源菜单"),
            ]));
        sec.Fields.Add(Field("WheelStep", "滚轮单次调节步长", "slider",
            JsonValue.Create(c.GetDouble("WheelStep", 2)), min: 1, max: 20, step: 1, wireInt: true));
    }

    private static JsonObject BuildControlCenterCanvasPayload(SchemaContext c, WidgetLayout widget)
    {
        JsonNode? ReadArray(string propName)
        {
            if (c.Raw is { ValueKind: JsonValueKind.Object } obj &&
                obj.TryGetProperty(propName, out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                return JsonNode.Parse(arr.GetRawText());
            }
            return null;
        }

        var activeGrid = (widget.Width, widget.Height) switch
        {
            (<= 2, <= 2) => "2x2",
            (>= 3, <= 2) => "4x2",
            _ => "4x4",
        };

        return new JsonObject
        {
            ["activeGrid"] = activeGrid,
            ["layout2x2"] = ReadArray("Layout2x2"),
            ["layout4x2"] = ReadArray("Layout4x2"),
            ["layout4x4"] = ReadArray("Layout4x4"),
        };
    }

    private static void BuildControlCenter(SchemaContext c, WidgetLayout widget)
    {
        c.Category = "系统状态";
        c.Title = "控制中心";
        c.HasNativeAdvanced = false;

        var canvasSec = c.Section("画布模块布局");
        canvasSec.Fields.Add(Field("ControlCenterCanvas", "画布网格编辑器", "control-center-canvas",
            BuildControlCenterCanvasPayload(c, widget)));

        var sec = c.Section("交互");
        sec.Fields.Add(Field("WheelStep", "滚轮单次调节步长", "slider",
            JsonValue.Create(c.GetDouble("WheelStep", 2)), min: 1, max: 10, step: 1, unit: "%", wireInt: true));
    }

    private static void BuildMacOSControlCenter(SchemaContext c, WidgetLayout widget)
    {
        c.Category = "系统状态";
        c.Title = "控制中心";
        c.HasNativeAdvanced = false;

        var canvasSec = c.Section("画布模块布局");
        canvasSec.Fields.Add(Field("ControlCenterCanvas", "画布网格编辑器", "control-center-canvas",
            BuildControlCenterCanvasPayload(c, widget)));

        var disp = c.Section("外观与交互");
        disp.Fields.Add(Field("ShowLabels", "显示模块文字标签", "switch",
            JsonValue.Create(c.GetBool("ShowLabels", false)),
            hint: "关闭后呈现纯图标控制中心风格"));
        disp.Fields.Add(Field("ShowSliderPercent", "滑块显示百分比数值", "switch",
            JsonValue.Create(c.GetBool("ShowSliderPercent", false))));
        disp.Fields.Add(Field("IconScalePercent", "图标大小缩放", "slider",
            JsonValue.Create(c.GetDouble("IconScalePercent", 100)), min: 70, max: 140, step: 5, unit: "%", wireInt: true));
        disp.Fields.Add(Field("WheelStep", "滚轮单次调节步长", "slider",
            JsonValue.Create(c.GetDouble("WheelStep", 2)), min: 1, max: 10, step: 1, unit: "%", wireInt: true));
    }

    private static void BuildMacOSMultiDashboard(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "多指标看板";
        c.HasNativeAdvanced = false;

        (string, string)[] metricOpts =
        [
            ("0", "处理器 (CPU)"),
            ("1", "内存 (RAM)"),
            ("2", "磁盘读写"),
            ("3", "网络吞吐"),
            ("4", "电池电量"),
        ];

        var slots = c.Section("监控指标组合");
        slots.Fields.Add(Field("Slot0", "指标 1", "select",
            JsonValue.Create(NormalizeEnum(c, "Slot0", "0", ("0", "CpuUsage"), ("1", "RamUsage"), ("2", "DiskUsage"), ("3", "NetworkUsage"), ("4", "BatteryLevel"))),
            wireInt: true, options: metricOpts));
        slots.Fields.Add(Field("Slot1", "指标 2", "select",
            JsonValue.Create(NormalizeEnum(c, "Slot1", "1", ("0", "CpuUsage"), ("1", "RamUsage"), ("2", "DiskUsage"), ("3", "NetworkUsage"), ("4", "BatteryLevel"))),
            wireInt: true, options: metricOpts));
        slots.Fields.Add(Field("Slot2", "指标 3", "select",
            JsonValue.Create(NormalizeEnum(c, "Slot2", "2", ("0", "CpuUsage"), ("1", "RamUsage"), ("2", "DiskUsage"), ("3", "NetworkUsage"), ("4", "BatteryLevel"))),
            wireInt: true, options: metricOpts));
        slots.Fields.Add(Field("Slot3", "指标 4", "select",
            JsonValue.Create(NormalizeEnum(c, "Slot3", "3", ("0", "CpuUsage"), ("1", "RamUsage"), ("2", "DiskUsage"), ("3", "NetworkUsage"), ("4", "BatteryLevel"))),
            wireInt: true, options: metricOpts));

        var style = c.Section("外观");
        var colorMode = NormalizeEnum(c, "ColorMode", "0", ("0", "LoadThreshold"), ("1", "MetricAccent"));
        style.Fields.Add(Field("ColorMode", "圆环配色模式", "segmented", JsonValue.Create(colorMode),
            wireInt: true,
            options: [("0", "按负载绿/黄/红"), ("1", "按指标区分色")]));
        style.Fields.Add(Field("ShowMetricLabelInMedium", "4×2 百分比下方显示指标简称", "switch",
            JsonValue.Create(c.GetBool("ShowMetricLabelInMedium", false))));
    }

    private static void BuildMacOSStorage(SchemaContext c)
    {
        BuildStorage(c);
        c.Category = "系统状态";
        c.Title = "磁盘存储";
        c.HasNativeAdvanced = false;
    }

    // ==================== Productivity ====================

    private static void BuildPomodoro(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "番茄钟";
        var dur = c.Section("专注与休息时长");
        dur.Fields.Add(Field("FocusMinutes", "专注时长", "slider", JsonValue.Create(c.GetDouble("FocusMinutes", 25)),
            min: 5, max: 90, step: 1, unit: "分钟", wireInt: true));
        dur.Fields.Add(Field("ShortBreakMinutes", "短休息时长", "slider", JsonValue.Create(c.GetDouble("ShortBreakMinutes", 5)),
            min: 1, max: 30, step: 1, unit: "分钟", wireInt: true));
        dur.Fields.Add(Field("LongBreakMinutes", "长休息时长", "slider", JsonValue.Create(c.GetDouble("LongBreakMinutes", 15)),
            min: 5, max: 60, step: 1, unit: "分钟", wireInt: true));
        dur.Fields.Add(Field("LongBreakInterval", "长休息间隔轮数", "slider", JsonValue.Create(c.GetDouble("LongBreakInterval", 4)),
            min: 2, max: 8, step: 1, unit: "轮", wireInt: true));

        var behav = c.Section("自动化与提醒");
        behav.Fields.Add(Field("AutoStartBreaks", "专注结束后自动开始休息", "switch", JsonValue.Create(c.GetBool("AutoStartBreaks", false))));
        behav.Fields.Add(Field("AutoStartFocus", "休息结束后自动开始专注", "switch", JsonValue.Create(c.GetBool("AutoStartFocus", false))));
        behav.Fields.Add(Field("SoundEnabled", "阶段结束播放提示音", "switch", JsonValue.Create(c.GetBool("SoundEnabled", true))));
    }

    private static void BuildReminders(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "待办清单";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理待办条目…";

        var sec = c.Section("清单设置");
        sec.Fields.Add(Field("ListName", "清单标题", "text", JsonValue.Create(c.GetString("ListName", "清单")),
            placeholder: "例如 今日待办、工作清单"));
        sec.Fields.Add(Field("DeleteOnCheck", "勾选完成时自动删除条目", "switch", JsonValue.Create(c.GetBool("DeleteOnCheck", false))));
        sec.Fields.Add(Field("AllowInlineEdit", "允许在桌面卡片上直接双击编辑", "switch", JsonValue.Create(c.GetBool("AllowInlineEdit", false)),
            hint: "关闭时双击打开独立编辑弹窗"));
    }

    private static void BuildNote(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "便签";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "打开文件绑定与 Markdown 配色…";

        var header = c.Section("顶栏与标题");
        header.Fields.Add(Field("Title", "便签标题", "text", JsonValue.Create(c.GetString("Title", "便签")),
            placeholder: "输入便签标题"));
        var hMode = NormalizeEnum(c, "HeaderMode", "0", ("0", "BarAndTitle"), ("1", "BarOnly"), ("2", "Hidden"));
        header.Fields.Add(Field("HeaderMode", "顶栏显示模式", "segmented", JsonValue.Create(hMode),
            wireInt: true,
            options: [("0", "顶栏与标题"), ("1", "仅顶栏"), ("2", "隐藏顶栏")]));
        if (hMode != "2")
        {
            header.Fields.Add(Field("HeaderText", "自定义顶栏文字", "text", JsonValue.Create(c.GetString("HeaderText", "")),
                placeholder: "留空则显示便签标题"));
            header.Fields.Add(Field("HeaderHeight", "顶栏高度", "slider", JsonValue.Create(c.GetDouble("HeaderHeight", 44)),
                min: 24, max: 96, step: 2, unit: "px", wireInt: true));
            header.Fields.Add(Field("HeaderOpacity", "顶栏不透明度", "slider", JsonValue.Create(c.GetDouble("HeaderOpacity", 0.3)),
                min: 0.0, max: 1.0, step: 0.05));
        }

        var body = c.Section("正文与编辑");
        body.Fields.Add(Field("Markdown", "启用 Markdown 渲染", "switch", JsonValue.Create(c.GetBool("Markdown", true))));
        body.Fields.Add(Field("AllowInlineEdit", "允许在卡片上双击直接编辑", "switch", JsonValue.Create(c.GetBool("AllowInlineEdit", false))));
        body.Fields.Add(Field("BodyPadding", "正文左右内边距", "slider", JsonValue.Create(c.GetDouble("BodyPadding", 12)),
            min: 4, max: 32, step: 1, unit: "px"));
        body.Fields.Add(Field("Content", "便签正文", "multiline", JsonValue.Create(c.GetString("Content", "")),
            placeholder: "支持纯文本或 Markdown 内容"));
    }

    private static void BuildCountdown(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "倒数日";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理倒数日事件列表…";

        var sec = c.Section("显示样式");
        var style = NormalizeEnum(c, "Style", "0", ("0", "MinimalNumber"), ("1", "ProgressCard"), ("2", "EventList"));
        sec.Fields.Add(Field("Style", "卡片样式", "segmented", JsonValue.Create(style),
            wireInt: true,
            options: [("0", "极简数字"), ("1", "进度卡片"), ("2", "事件列表")]));
        var gran = NormalizeEnum(c, "Granularity", "0", ("0", "Auto24Hours"), ("1", "DaysOnly"), ("2", "AlwaysPrecise"));
        sec.Fields.Add(Field("Granularity", "时间粒度", "select", JsonValue.Create(gran),
            wireInt: true,
            options: [("0", "24 小时内自动精确到分"), ("1", "仅按天显示"), ("2", "始终精确到时分")]));
        sec.Fields.Add(Field("ShowProgress", "显示时间进度条", "switch", JsonValue.Create(c.GetBool("ShowProgress", true))));
    }

    private static void BuildHabits(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "习惯打卡";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理习惯项目…";

        var sec = c.Section("视图与统计");
        var vm = NormalizeEnum(c, "ViewMode", "0", ("0", "List"), ("1", "SingleFocus"), ("2", "Heatmap"));
        sec.Fields.Add(Field("ViewMode", "显示视图", "segmented", JsonValue.Create(vm),
            wireInt: true,
            options: [("0", "列表"), ("1", "单项聚焦"), ("2", "热力图")]));
        sec.Fields.Add(Field("ShowStreak", "显示连续打卡天数", "switch", JsonValue.Create(c.GetBool("ShowStreak", true))));
        sec.Fields.Add(Field("ShowTargetProgress", "显示目标完成进度", "switch", JsonValue.Create(c.GetBool("ShowTargetProgress", true))));
    }

    private static void BuildProgress(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "时间进度";

        var mode = NormalizeEnum(c, "Mode", "0", ("0", "Year"), ("1", "Month"), ("2", "Week"), ("3", "Day"), ("4", "Life"));
        var sec = c.Section("进度维度");
        sec.Fields.Add(Field("Mode", "统计周期", "select", JsonValue.Create(mode),
            wireInt: true,
            options: [("0", "今年进度"), ("1", "本月进度"), ("2", "本周进度"), ("3", "今日进度"), ("4", "人生进度")]));
        if (mode == "3")
        {
            var dg = NormalizeEnum(c, "DayGranularity", "0", ("0", "Minutes10"), ("1", "Minutes15"), ("2", "Minutes30"), ("3", "Hour1"));
            sec.Fields.Add(Field("DayGranularity", "每日点阵粒度", "select", JsonValue.Create(dg),
                wireInt: true,
                options: [("0", "每 10 分钟一点"), ("1", "每 15 分钟一点"), ("2", "每 30 分钟一点"), ("3", "每 1 小时一点")]));
        }
        if (mode == "4")
        {
            sec.Fields.Add(Field("BirthDate", "出生日期", "text", JsonValue.Create(c.GetString("BirthDate", "")),
                placeholder: "YYYY-MM-DD，例如 2002-05-01"));
            sec.Fields.Add(Field("LifeExpectancyYears", "预期寿命（岁）", "number",
                JsonValue.Create(c.GetDouble("LifeExpectancyYears", 80)), min: 30, max: 120, step: 1, wireInt: true));
        }
        sec.Fields.Add(Field("CustomTitle", "自定义标题", "text", JsonValue.Create(c.GetString("CustomTitle", "")),
            placeholder: "留空使用默认标题"));

        var style = c.Section("外观与显示");
        var shape = NormalizeEnum(c, "DotShape", "0", ("0", "Circle"), ("1", "Square"), ("2", "RoundedSquare"));
        style.Fields.Add(Field("DotShape", "刻度点形状", "segmented", JsonValue.Create(shape),
            wireInt: true,
            options: [("0", "圆形"), ("1", "方形"), ("2", "圆角方块")]));
        style.Fields.Add(Field("ShowHeader", "显示顶部标题", "switch", JsonValue.Create(c.GetBool("ShowHeader", true))));
        style.Fields.Add(Field("ShowPercentage", "显示进度百分比", "switch", JsonValue.Create(c.GetBool("ShowPercentage", true))));
        style.Fields.Add(Field("ShowCount", "显示已过 / 总计数", "switch", JsonValue.Create(c.GetBool("ShowCount", true))));
    }

    private static void BuildMacOSTimeProgress(SchemaContext c)
    {
        BuildProgress(c);
        c.Category = "时钟与日历";

        var colorSec = c.Section("配色设置");
        var theme = NormalizeEnum(c, "ColorTheme", "0",
            ("0", "Default"),
            ("1", "Ocean"),
            ("2", "Sunset"),
            ("3", "Lavender"),
            ("4", "Mint"),
            ("5", "Rose"),
            ("6", "Custom"));
        colorSec.Fields.Add(Field("ColorTheme", "配色方案", "select", JsonValue.Create(theme),
            wireInt: true,
            options:
            [
                ("0", "默认翠绿"),
                ("1", "深海蓝"),
                ("2", "落日橙"),
                ("3", "星云紫"),
                ("4", "薄荷青"),
                ("5", "绯红玫"),
                ("6", "自定义颜色"),
            ]));

        if (theme == "6")
        {
            colorSec.Fields.Add(Field("PassedColorHex", "已过刻度与进度条", "color",
                JsonValue.Create(c.GetString("PassedColorHex", "#30D158"))));
            colorSec.Fields.Add(Field("CurrentColorHex", "当前刻度高亮", "color",
                JsonValue.Create(c.GetString("CurrentColorHex", "#FF375F"))));
            var customRem = c.GetBool("UseCustomRemainingColor", false);
            colorSec.Fields.Add(Field("UseCustomRemainingColor", "自定义未到刻度色", "switch",
                JsonValue.Create(customRem)));
            if (customRem)
            {
                colorSec.Fields.Add(Field("RemainingColorHex", "未到刻度颜色", "color",
                    JsonValue.Create(c.GetString("RemainingColorHex", "#48484A"))));
            }
        }

        colorSec.Fields.Add(Field("ApplyColorInGlass", "玻璃模式保留配色", "switch",
            JsonValue.Create(c.GetBool("ApplyColorInGlass", false)),
            hint: "开启后，在清透或着色液态玻璃模式下也保留所选刻度颜色"));
    }

    private static void BuildTimetable(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "课程表";
        c.HasNativeAdvanced = false;

        var sec = c.Section("小组件显示");
        sec.Fields.Add(Field("ShowRoom", "显示上课教室", "switch", JsonValue.Create(c.GetBool("ShowRoom", true))));
        sec.Fields.Add(Field("ShowTeacher", "显示任课教师", "switch", JsonValue.Create(c.GetBool("ShowTeacher", false))));
    }

    // ==================== Launcher ====================

    private static void BuildFolder(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "文件夹";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理固定文件与选择监听目录…";

        var layout = c.Section("布局与图标");
        layout.Fields.Add(Field("LayoutMode", "排列模式", "segmented", JsonValue.Create(c.GetString("LayoutMode", "Grid")),
            options: [("Grid", "图标网格"), ("List", "纵向列表")]));
        layout.Fields.Add(Field("Columns", "每行列数", "slider", JsonValue.Create(c.GetDouble("Columns", 4)),
            min: 1, max: 8, step: 1, wireInt: true));
        layout.Fields.Add(Field("IconSize", "图标大小", "slider", JsonValue.Create(c.GetDouble("IconSize", 40)),
            min: 24, max: 72, step: 2, unit: "px"));
        layout.Fields.Add(Field("Padding", "卡片内边距", "slider", JsonValue.Create(c.GetDouble("Padding", 8)),
            min: 0, max: 24, step: 1, unit: "px", wireInt: true));
        layout.Fields.Add(Field("RowSpacing", "行间距", "slider", JsonValue.Create(c.GetDouble("RowSpacing", 4)),
            min: 0, max: 20, step: 1, unit: "px", wireInt: true));
        layout.Fields.Add(Field("HoverZoom", "悬停放大比例", "slider", JsonValue.Create(c.GetDouble("HoverZoom", 115)),
            min: 100, max: 150, step: 5, unit: "%"));
        layout.Fields.Add(Field("ShowScrollbar", "显示滚动条", "switch", JsonValue.Create(c.GetBool("ShowScrollbar", false))));

        var text = c.Section("标题与名称");
        var showTitle = c.GetBool("ShowTitle", false);
        text.Fields.Add(Field("ShowTitle", "显示左上角标题", "switch", JsonValue.Create(showTitle)));
        if (showTitle)
        {
            text.Fields.Add(Field("Title", "标题文字", "text", JsonValue.Create(c.GetString("Title", "文件夹"))));
            text.Fields.Add(Field("BoldTitle", "标题加粗", "switch", JsonValue.Create(c.GetBool("BoldTitle", true))));
        }
        var showNames = c.GetBool("ShowNames", true);
        text.Fields.Add(Field("ShowNames", "显示图标下方名称", "switch", JsonValue.Create(showNames)));
        if (showNames)
        {
            text.Fields.Add(Field("FontSize", "名称字号", "slider", JsonValue.Create(c.GetDouble("FontSize", 12)),
                min: 10, max: 20, step: 1, unit: "px"));
            text.Fields.Add(Field("MaxNameLines", "名称最多行数", "slider", JsonValue.Create(c.GetDouble("MaxNameLines", 2)),
                min: 1, max: 4, step: 1, wireInt: true));
            text.Fields.Add(Field("BoldNames", "名称加粗", "switch", JsonValue.Create(c.GetBool("BoldNames", false))));
        }

        var watch = c.Section("实时监听目录");
        watch.Fields.Add(Field("WatchFolder", "监听本地路径", "folder", JsonValue.Create(c.GetString("WatchFolder", "")),
            hint: "填写后自动同步该目录内容，留空则显示手动固定项",
            placeholder: "例如 C:\\Users\\...\\Desktop"));
        watch.Fields.Add(Field("WatchSortBy", "排序依据", "segmented", JsonValue.Create(c.GetString("WatchSortBy", "Name")),
            options: [("Name", "名称"), ("Modified", "修改时间"), ("Created", "创建时间")]));
        watch.Fields.Add(Field("DirectoriesFirst", "文件夹排在前面", "switch", JsonValue.Create(c.GetBool("DirectoriesFirst", true))));
        watch.Fields.Add(Field("SortDescending", "倒序排列", "switch", JsonValue.Create(c.GetBool("SortDescending", false))));
        watch.Fields.Add(Field("HideExtensions", "隐藏文件扩展名", "switch", JsonValue.Create(c.GetBool("HideExtensions", false))));
        watch.Fields.Add(Field("HideSubfolders", "隐藏子文件夹", "switch", JsonValue.Create(c.GetBool("HideSubfolders", false))));
        watch.Fields.Add(Field("ShowHiddenFiles", "显示隐藏文件", "switch", JsonValue.Create(c.GetBool("ShowHiddenFiles", false))));
    }

    private static void BuildBigFolder(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "大文件夹";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理文件夹内应用与文件…";

        var sec = c.Section("桌面外观");
        sec.Fields.Add(Field("FolderName", "文件夹名称", "text", JsonValue.Create(c.GetString("FolderName", "")),
            placeholder: "展开弹窗时显示的标题"));
        var density = NormalizeEnum(c, "Density", c.GetBool("DenseMode", false) ? "1" : "0",
            ("0", "Sparse"), ("1", "Dense"), ("2", "Custom"));
        sec.Fields.Add(Field("Density", "图标密度", "segmented", JsonValue.Create(density),
            wireInt: true,
            options: [("0", "标准稀疏"), ("1", "紧凑网格"), ("2", "自定义行列")]));
        if (density == "2")
        {
            sec.Fields.Add(Field("CustomColumns", "自定义列数", "slider", JsonValue.Create(c.GetDouble("CustomColumns", 3)),
                min: 2, max: 6, step: 1, wireInt: true));
            sec.Fields.Add(Field("CustomRows", "自定义行数", "slider", JsonValue.Create(c.GetDouble("CustomRows", 3)),
                min: 2, max: 6, step: 1, wireInt: true));
        }
        sec.Fields.Add(Field("Padding", "内边距", "slider", JsonValue.Create(c.GetDouble("Padding", 10)),
            min: 0, max: 24, step: 1, unit: "px", wireInt: true));
        sec.Fields.Add(Field("Spacing", "图标间距", "slider", JsonValue.Create(c.GetDouble("Spacing", 8)),
            min: 2, max: 20, step: 1, unit: "px", wireInt: true));
        sec.Fields.Add(Field("HoverZoom", "悬停放大比例", "slider", JsonValue.Create(c.GetDouble("HoverZoom", 115)),
            min: 100, max: 150, step: 5, unit: "%"));

        var popup = c.Section("展开弹窗设置");
        popup.Fields.Add(Field("PopupColumns", "弹窗列数", "slider", JsonValue.Create(c.GetDouble("PopupColumns", 4)),
            min: 2, max: 8, step: 1, wireInt: true));
        popup.Fields.Add(Field("PopupIconSize", "弹窗图标大小", "slider", JsonValue.Create(c.GetDouble("PopupIconSize", 40)),
            min: 24, max: 72, step: 2, unit: "px", wireInt: true));
        popup.Fields.Add(Field("PopupShowNames", "弹窗中显示名称", "switch", JsonValue.Create(c.GetBool("PopupShowNames", true))));
        popup.Fields.Add(Field("PopupShowExtensions", "显示文件扩展名", "switch", JsonValue.Create(c.GetBool("PopupShowExtensions", false))));
    }

    private static void BuildSingleFile(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "单文件快捷入口";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "浏览选择目标文件…";

        var sec = c.Section("目标与图标");
        sec.Fields.Add(Field("Path", "文件或程序路径", "text", JsonValue.Create(c.GetString("Path", "")),
            placeholder: "输入完整本地路径"));
        sec.Fields.Add(Field("IconPercent", "图标占比", "slider", JsonValue.Create(c.GetDouble("IconPercent", 70)),
            min: 30, max: 100, step: 5, unit: "%"));
        sec.Fields.Add(Field("HoverZoom", "悬停放大比例", "slider", JsonValue.Create(c.GetDouble("HoverZoom", 120)),
            min: 100, max: 200, step: 5, unit: "%"));
    }

    private static void BuildSingleLink(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "网页快捷入口";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "自定义网站图标与浏览器…";

        var sec = c.Section("网址与外观");
        sec.Fields.Add(Field("Url", "目标网址", "text", JsonValue.Create(c.GetString("Url", "")),
            placeholder: "https://..."));
        sec.Fields.Add(Field("Title", "显示标题", "text", JsonValue.Create(c.GetString("Title", "")),
            placeholder: "悬停提示名称"));
        sec.Fields.Add(Field("BrowserPath", "指定浏览器路径", "text", JsonValue.Create(c.GetString("BrowserPath", "")),
            placeholder: "留空使用系统默认浏览器"));
        sec.Fields.Add(Field("IconPercent", "图标占比", "slider", JsonValue.Create(c.GetDouble("IconPercent", 70)),
            min: 30, max: 100, step: 5, unit: "%"));
        sec.Fields.Add(Field("HoverZoom", "悬停放大比例", "slider", JsonValue.Create(c.GetDouble("HoverZoom", 120)),
            min: 100, max: 200, step: 5, unit: "%"));
    }

    private static void BuildSearch(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "快捷搜索栏";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理自定义搜索引擎…";

        var sec = c.Section("搜索引擎与行为");
        sec.Fields.Add(Field("CurrentEngineId", "默认搜索引擎", "select",
            JsonValue.Create(c.GetString("CurrentEngineId", "google")),
            options:
            [
                ("google", "Google"),
                ("bing", "Bing 必应"),
                ("baidu", "百度"),
                ("duckduckgo", "DuckDuckGo"),
                ("github", "GitHub"),
                ("bilibili", "哔哩哔哩"),
            ]));
        sec.Fields.Add(Field("ClearInputAfterSearch", "搜索后自动清空输入框", "switch",
            JsonValue.Create(c.GetBool("ClearInputAfterSearch", true))));
        sec.Fields.Add(Field("SaveHistory", "保存最近搜索历史", "switch",
            JsonValue.Create(c.GetBool("SaveHistory", true))));
    }


    private static void BuildMacOSMusic(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "媒体播放器";

        var sec = c.Section("外观与交互");
        sec.Fields.Add(Field("ThemeStyle", "背景主题风格", "select",
            JsonValue.Create(c.GetString("ThemeStyle", "Dynamic")),
            options:
            [
                ("Dynamic", "专辑封面动态取色"),
                ("AppleRed", "经典红"),
                ("Minimal", "极简深浅卡片"),
            ]));
        sec.Fields.Add(Field("FullBleedSmallArt", "小组件 (2×2) 全出血专辑封面", "switch",
            JsonValue.Create(c.GetBool("FullBleedSmallArt", true))));
        sec.Fields.Add(Field("ShowProgressBar", "显示可拖动播放进度条", "switch",
            JsonValue.Create(c.GetBool("ShowProgressBar", true))));
        sec.Fields.Add(Field("ShowPlayerBadge", "显示播放来源标签", "switch",
            JsonValue.Create(c.GetBool("ShowPlayerBadge", false))));
    }

    private static void BuildMacOSClipboard(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "剪贴板";

        var disp = c.Section("显示筛选");
        disp.Fields.Add(Field("DisplayFilter", "小组件显示内容", "select",
            JsonValue.Create(c.GetString("DisplayFilter", "All")),
            hint: "仅控制此桌面小组件的展示范围；全局剪贴板历史由「剪贴板」原生应用统一管理",
            options:
            [
                ("All", "全部记录"),
                ("Pinned", "仅显示已置顶"),
                ("Text", "仅显示文本与链接"),
                ("Images", "仅显示图片"),
                ("Files", "仅显示文件"),
            ]));
        disp.Fields.Add(Field("ShowTimestamp", "显示相对时间", "switch",
            JsonValue.Create(c.GetBool("ShowTimestamp", true))));

        var ui = c.Section("交互");
        ui.Fields.Add(Field("ClickItemToCopy", "点击条目直接复制（点击标题栏打开剪贴板应用）", "switch",
            JsonValue.Create(c.GetBool("ClickItemToCopy", true))));
    }

    private static (int Columns, int Rows) ResolveGridSpan(WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        if (currentSpan is { } s)
            return (Math.Clamp(s.Columns, 1, 12), Math.Clamp(s.Rows, 1, 12));
        int cols = widget.Width > 24 ? (int)Math.Round(widget.Width / 100.0) : (widget.Width > 0 ? widget.Width : 2);
        int rows = widget.Height > 24 ? (int)Math.Round(widget.Height / 100.0) : (widget.Height > 0 ? widget.Height : 2);
        return (Math.Clamp(cols, 1, 12), Math.Clamp(rows, 1, 12));
    }

    private static void BuildMacOSFolder(SchemaContext c, WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        c.Category = "快捷启动";
        c.Title = "文件展示框";

        var (curCols, curRows) = ResolveGridSpan(widget, currentSpan);
        var sizeSec = c.Section("自定义尺寸 (m × n)");
        sizeSec.Fields.Add(Field("__widgetWidth", "宽度列数 (m)", "slider",
            JsonValue.Create(curCols),
            min: 1, max: 12, step: 1, wireInt: true));
        sizeSec.Fields.Add(Field("__widgetHeight", "高度行数 (n)", "slider",
            JsonValue.Create(curRows),
            min: 1, max: 12, step: 1, wireInt: true));

        var disp = c.Section("外观与布局");
        disp.Fields.Add(Field("Title", "标题文字", "text", JsonValue.Create(c.GetString("Title", ""))));
        disp.Fields.Add(Field("ShowTitle", "显示顶部标题", "switch", JsonValue.Create(c.GetBool("ShowTitle", false))));
        disp.Fields.Add(Field("LayoutMode", "排列方式", "select",
            JsonValue.Create(c.GetString("LayoutMode", "Grid")),
            options: [("Grid", "图标网格"), ("List", "紧凑列表")]));
        disp.Fields.Add(Field("Columns", "每行列数（0 为自动适应）", "slider",
            JsonValue.Create(c.GetDouble("Columns", 0)), min: 0, max: 12, step: 1, wireInt: true));
        disp.Fields.Add(Field("IconSize", "图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("IconSize", 42)), min: 24, max: 72, step: 2, wireInt: true));
        disp.Fields.Add(Field("ShowNames", "显示文件名", "switch", JsonValue.Create(c.GetBool("ShowNames", true))));
        disp.Fields.Add(Field("HideExtensions", "隐藏文件扩展名", "switch", JsonValue.Create(c.GetBool("HideExtensions", false))));

        var watch = c.Section("本地目录实时监听");
        watch.Fields.Add(Field("WatchFolder", "监听目录", "folder",
            JsonValue.Create(c.GetString("WatchFolder", "")),
            hint: "留空则显示拖入固定的文件；选择目录后实时同步内容"));
        watch.Fields.Add(Field("WatchSortBy", "排序方式", "select",
            JsonValue.Create(c.GetString("WatchSortBy", "Name")),
            options: [("Name", "名称"), ("Modified", "修改时间"), ("Created", "创建时间")]));
        watch.Fields.Add(Field("DirectoriesFirst", "文件夹排在前面", "switch", JsonValue.Create(c.GetBool("DirectoriesFirst", true))));
        watch.Fields.Add(Field("SortDescending", "倒序排列", "switch", JsonValue.Create(c.GetBool("SortDescending", false))));
        watch.Fields.Add(Field("ShowHiddenFiles", "显示隐藏文件", "switch", JsonValue.Create(c.GetBool("ShowHiddenFiles", false))));
        watch.Fields.Add(Field("HideSubfolders", "仅显示文件（隐藏子目录）", "switch", JsonValue.Create(c.GetBool("HideSubfolders", false))));
    }

    private static void BuildMacOSBigFolder(SchemaContext c, WidgetLayout widget, (int Columns, int Rows)? currentSpan)
    {
        c.Category = "快捷启动";
        c.Title = "大文件夹";

        var (curCols, curRows) = ResolveGridSpan(widget, currentSpan);
        var sizeSec = c.Section("自定义尺寸 (m × n)");
        sizeSec.Fields.Add(Field("__widgetWidth", "宽度列数 (m)", "slider",
            JsonValue.Create(curCols),
            min: 1, max: 12, step: 1, wireInt: true));
        sizeSec.Fields.Add(Field("__widgetHeight", "高度行数 (n)", "slider",
            JsonValue.Create(curRows),
            min: 1, max: 12, step: 1, wireInt: true));

        var grid = c.Section("收起态图标网格");
        grid.Fields.Add(Field("FolderName", "文件夹名称", "text", JsonValue.Create(c.GetString("FolderName", "大文件夹"))));
        grid.Fields.Add(Field("Density", "图标密度", "select",
            JsonValue.Create(c.GetString("Density", "Sparse")),
            options: [("Sparse", "宽松"), ("Dense", "紧凑"), ("Custom", "自定义行列")]));
        grid.Fields.Add(Field("CustomColumns", "自定义图标列数", "slider",
            JsonValue.Create(c.GetDouble("CustomColumns", 3)), min: 1, max: 10, step: 1, wireInt: true));
        grid.Fields.Add(Field("CustomRows", "自定义图标行数", "slider",
            JsonValue.Create(c.GetDouble("CustomRows", 3)), min: 1, max: 10, step: 1, wireInt: true));
        grid.Fields.Add(Field("Padding", "内边距 (px)", "slider",
            JsonValue.Create(c.GetDouble("Padding", 12)), min: 6, max: 28, step: 1, wireInt: true));
        grid.Fields.Add(Field("Spacing", "图标间距 (px)", "slider",
            JsonValue.Create(c.GetDouble("Spacing", 10)), min: 4, max: 24, step: 1, wireInt: true));

        var exp = c.Section("原位展开视图");
        exp.Fields.Add(Field("ExpandedIconSize", "展开态图标大小 (px)", "slider",
            JsonValue.Create(c.GetDouble("ExpandedIconSize", 46)), min: 32, max: 68, step: 2, wireInt: true));
        exp.Fields.Add(Field("ExpandedShowNames", "展开态显示名称", "switch",
            JsonValue.Create(c.GetBool("ExpandedShowNames", true))));
        exp.Fields.Add(Field("ExpandedHideExtensions", "隐藏文件扩展名", "switch",
            JsonValue.Create(c.GetBool("ExpandedHideExtensions", true))));
    }

    private static void BuildMacOSClock(SchemaContext c, string subLower)
    {
        c.Category = "时钟与日历";
        var isClockII = subLower.Contains("clockii") && !subLower.Contains("clockiii");
        var isClockIII = subLower.Contains("clockiii");
        c.Title = isClockIII ? "时钟 III"
            : isClockII ? "时钟 II"
            : "时钟 I";

        var sec = c.Section("时钟显示");
        sec.Fields.Add(Field("TimeZoneId", "时区", "select",
            JsonValue.Create(c.GetString("TimeZoneId", "")),
            options: [
                ("", "跟随系统本地时区"),
                ("China Standard Time", "北京 / 上海 (UTC+8)"),
                ("Tokyo Standard Time", "东京 (UTC+9)"),
                ("Pacific Standard Time", "库比蒂诺 / 洛杉矶 (PST)"),
                ("Eastern Standard Time", "纽约 (EST)"),
                ("GMT Standard Time", "伦敦 (GMT)"),
                ("Romance Standard Time", "巴黎 (CET)"),
                ("AUS Eastern Standard Time", "悉尼 (AEST)"),
            ]));
        if (!isClockII)
        {
            sec.Fields.Add(Field("ShowSecondHand", "显示秒针", "switch",
                JsonValue.Create(c.GetBool("ShowSecondHand", true))));
        }
    }

    private static void BuildMacOSWorldClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "世界时钟";
        var sec = c.Section("说明");
        sec.Fields.Add(Field("_info", "城市管理", "text",
            JsonValue.Create("点击桌面世界时钟组件可打开时钟应用管理城市"),
            hint: "当前展示库比蒂诺、东京、悉尼、巴黎四个城市"));
    }

    private static void BuildMacOSCalendar(SchemaContext c, string subLower)
    {
        c.Category = "时钟与日历";
        c.Title = subLower.Contains("day") ? "日历 · 今日日期"
            : subLower.Contains("schedule") ? "日历 · 日程"
            : subLower.Contains("list") ? "日历 · 列表"
            : "日历 · 月视图";
        var sec = c.Section("日历显示");
        sec.Fields.Add(Field("ShowLunar", "显示农历与节气", "switch",
            JsonValue.Create(c.GetBool("ShowLunar", true))));
    }

    private static void BuildMacOSNotes(SchemaContext c, string subLower)
    {
        c.Category = "任务效率";
        c.Title = subLower.Contains("single") ? "备忘录 · 单条" : "备忘录 · 文件夹";
        var sec = c.Section("备忘录显示");
        sec.Fields.Add(Field("FolderName", "显示的分组名称", "text",
            JsonValue.Create(c.GetString("FolderName", "备忘录")),
            hint: "填写备忘录应用中的分组名，留空默认显示全部备忘录"));
    }

    private static void BuildMacOSReminders(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "提醒事项";
        var sec = c.Section("列表显示");
        sec.Fields.Add(Field("ListTitle", "显示列表名称", "text",
            JsonValue.Create(c.GetString("ListTitle", "提醒事项"))));
        sec.Fields.Add(Field("ShowCompleted", "显示已完成事项", "switch",
            JsonValue.Create(c.GetBool("ShowCompleted", false))));
    }

    private static void BuildMacOSTranslator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "翻译";

        var lang = c.Section("语言与引擎");
        lang.Fields.Add(Field("SourceLanguage", "默认源语言", "select",
            JsonValue.Create(c.GetString("SourceLanguage", "auto")),
            options: [
                ("auto", "自动检测"), ("zh", "简体中文"), ("en", "英语"),
                ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"),
                ("de", "德语"), ("es", "西班牙语"), ("ru", "俄语"),
            ]));
        lang.Fields.Add(Field("TargetLanguage", "默认目标语言", "select",
            JsonValue.Create(c.GetString("TargetLanguage", "zh")),
            options: [
                ("zh", "简体中文"), ("en", "英语"), ("ja", "日语"),
                ("ko", "韩语"), ("fr", "法语"), ("de", "德语"),
                ("es", "西班牙语"), ("ru", "俄语"),
            ]));
        lang.Fields.Add(Field("Engine", "翻译引擎", "select",
            JsonValue.Create(c.GetString("Engine", "Youdao")),
            options: [
                ("Youdao", "有道翻译（免费 · 失败自动回退）"),
                ("MyMemory", "MyMemory（免费 · 失败自动回退）"),
                ("Baidu", "百度翻译（需配置 API）"),
                ("DeepLX", "DeepLX（自建接口）"),
            ]));
        lang.Fields.Add(Field("AutoTranslate", "输入停顿自动翻译", "switch",
            JsonValue.Create(c.GetBool("AutoTranslate", true))));

        var api = c.Section("自定义引擎凭据（可选）");
        api.Fields.Add(Field("BaiduAppId", "百度翻译 App ID", "text",
            JsonValue.Create(c.GetString("BaiduAppId", ""))));
        api.Fields.Add(Field("BaiduSecretKey", "百度翻译密钥", "text",
            JsonValue.Create(c.GetString("BaiduSecretKey", ""))));
        api.Fields.Add(Field("CustomUrl", "DeepLX 接口地址", "text",
            JsonValue.Create(c.GetString("CustomUrl", "http://127.0.0.1:1188/translate"))));
    }

    private static void BuildMacOSCalculator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "计算器";

        var fmt = c.Section("显示与精度");
        fmt.Fields.Add(Field("DecimalPlaces", "保留小数位数", "slider",
            JsonValue.Create(c.GetDouble("DecimalPlaces", 6)),
            min: 0, max: 10, step: 1, wireInt: true));
        fmt.Fields.Add(Field("UseThousandsSeparator", "千位分隔符", "switch",
            JsonValue.Create(c.GetBool("UseThousandsSeparator", true))));
        fmt.Fields.Add(Field("DefaultAngleMode", "默认三角函数单位", "select",
            JsonValue.Create(c.GetString("DefaultAngleMode", "DEG")),
            options: [("DEG", "角度制 (DEG)"), ("RAD", "弧度制 (RAD)")]));

        var hist = c.Section("历史记录");
        hist.Fields.Add(Field("MaxHistoryItems", "历史保留条数", "slider",
            JsonValue.Create(c.GetDouble("MaxHistoryItems", 30)),
            min: 5, max: 100, step: 5, wireInt: true));
        hist.Fields.Add(Field("ClickHistoryToCopy", "点击历史直接复制结果", "switch",
            JsonValue.Create(c.GetBool("ClickHistoryToCopy", false))));
    }

    private static void BuildMacOSPhoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "画框相册";

        var src = c.Section("图片来源");
        src.Fields.Add(Field("FolderPath", "相册文件夹", "folder",
            JsonValue.Create(c.GetString("FolderPath", ""))));
        src.Fields.Add(Field("ImagePath", "单张图片路径", "text",
            JsonValue.Create(c.GetString("ImagePath", ""))));

        var disp = c.Section("轮播与显示");
        disp.Fields.Add(Field("FitMode", "缩放模式", "select",
            JsonValue.Create(c.GetString("FitMode", "Fill")),
            options: [("Fill", "铺满裁剪 (Fill)"), ("Fit", "完整适应 (Fit)")]));
        disp.Fields.Add(Field("PlayOrder", "轮播顺序", "select",
            JsonValue.Create(c.GetString("PlayOrder", "Sequential")),
            options: [("Sequential", "顺序播放"), ("Random", "随机播放")]));
        disp.Fields.Add(Field("IntervalSeconds", "轮播间隔 (秒, 0 为手动)", "slider",
            JsonValue.Create(c.GetDouble("IntervalSeconds", 10)),
            min: 0, max: 120, step: 5, wireInt: true));
        disp.Fields.Add(Field("ShowCaption", "显示底部标题与序号", "switch",
            JsonValue.Create(c.GetBool("ShowCaption", false))));

        var inter = c.Section("交互");
        inter.Fields.Add(Field("ClickToNext", "单击切换下一张", "switch",
            JsonValue.Create(c.GetBool("ClickToNext", true))));
        inter.Fields.Add(Field("DoubleClickToOpen", "双击查看原图", "switch",
            JsonValue.Create(c.GetBool("DoubleClickToOpen", true))));
    }

    private static void BuildMacOSMap(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "地图";

        var loc = c.Section("位置与底图");
        loc.Fields.Add(Field("LocationName", "地点名称", "text",
            JsonValue.Create(c.GetString("LocationName", "北京 · 故宫博物院"))));
        loc.Fields.Add(Field("LocationSubtitle", "副标题", "text",
            JsonValue.Create(c.GetString("LocationSubtitle", "北京市东城区"))));
        loc.Fields.Add(Field("Latitude", "纬度", "number",
            JsonValue.Create(c.GetDouble("Latitude", 39.9042)),
            min: -85, max: 85, step: 0.0001));
        loc.Fields.Add(Field("Longitude", "经度", "number",
            JsonValue.Create(c.GetDouble("Longitude", 116.4074)),
            min: -180, max: 180, step: 0.0001));
        loc.Fields.Add(Field("Zoom", "默认缩放层级", "slider",
            JsonValue.Create(c.GetDouble("Zoom", 14)),
            min: 3, max: 18, step: 1, wireInt: true));
        loc.Fields.Add(Field("Provider", "地图底图源", "select",
            JsonValue.Create(c.GetString("Provider", "Amap")),
            options: [
                ("Amap", "高德标准"),
                ("AppleLight", "浅色极简"),
                ("AppleDark", "深色极简"),
                ("AmapSatellite", "高德卫星"),
                ("OpenStreetMap", "OpenStreetMap")
            ]));

        var ui = c.Section("界面元素");
        ui.Fields.Add(Field("ShowPin", "显示中心定位点", "switch",
            JsonValue.Create(c.GetBool("ShowPin", true))));
        ui.Fields.Add(Field("ShowInfoPill", "显示地点胶囊", "switch",
            JsonValue.Create(c.GetBool("ShowInfoPill", true))));
        ui.Fields.Add(Field("ShowControls", "显示缩放按钮", "switch",
            JsonValue.Create(c.GetBool("ShowControls", true))));
        ui.Fields.Add(Field("ShowScaleBar", "显示比例尺", "switch",
            JsonValue.Create(c.GetBool("ShowScaleBar", true))));
        ui.Fields.Add(Field("AllowMapDrag", "允许拖拽平移与滚轮缩放", "switch",
            JsonValue.Create(c.GetBool("AllowMapDrag", true))));
    }

    private static void BuildMacOSHitokoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "一言";

        var src = c.Section("内容与刷新");
        src.Fields.Add(Field("Category", "语句分类", "select",
            JsonValue.Create(c.GetString("Category", "all")),
            options: [
                ("all", "全部随机"),
                ("a", "动画"),
                ("b", "漫画"),
                ("c", "游戏"),
                ("d", "文学"),
                ("e", "原创"),
                ("f", "网络"),
                ("h", "影视"),
                ("i", "诗词"),
                ("j", "网易云"),
                ("k", "哲学"),
                ("l", "抖机灵")
            ]));
        src.Fields.Add(Field("RefreshMinutes", "自动刷新间隔 (分钟, 0 为关闭)", "slider",
            JsonValue.Create(c.GetDouble("RefreshMinutes", 30)),
            min: 0, max: 240, step: 5, wireInt: true));

        var ui = c.Section("显示与交互");
        ui.Fields.Add(Field("ShowCategoryBadge", "显示分类标签", "switch",
            JsonValue.Create(c.GetBool("ShowCategoryBadge", true))));
        ui.Fields.Add(Field("ShowSource", "显示出处与作者", "switch",
            JsonValue.Create(c.GetBool("ShowSource", true))));
        ui.Fields.Add(Field("ClickToRefresh", "单击切换下一句", "switch",
            JsonValue.Create(c.GetBool("ClickToRefresh", true))));
    }

    private static void BuildShortcuts(SchemaContext c)
    {
        c.Category = "快捷启动";
        c.Title = "快捷指令";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理快捷指令列表…";

        var sec = c.Section("卡片显示");
        sec.Fields.Add(Field("MaxTiles", "最多显示磁贴数", "slider", JsonValue.Create(c.GetDouble("MaxTiles", 8)),
            min: 1, max: 24, step: 1, wireInt: true));
        sec.Fields.Add(Field("ConfirmBeforeRun", "执行指令前二次确认", "switch",
            JsonValue.Create(c.GetBool("ConfirmBeforeRun", false))));
    }

    // ==================== Lifestyle ====================

    private static void BuildMusic(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "音乐播放器";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "配置播放器识别规则…";

        var sec = c.Section("播放与外观");
        sec.Fields.Add(Field("AutoDetect", "自动检测正在播放的音乐应用", "switch", JsonValue.Create(c.GetBool("AutoDetect", true))));
        sec.Fields.Add(Field("AmbientGlow", "封面氛围光晕", "switch", JsonValue.Create(c.GetBool("AmbientGlow", true))));
        sec.Fields.Add(Field("ShowProgressBar", "显示播放进度条", "switch", JsonValue.Create(c.GetBool("ShowProgressBar", true))));
    }

    private static void BuildPicture(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "相册照片";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理图片与裁剪区域…";

        var sec = c.Section("轮播与显示");
        var interval = NormalizeEnum(c, "Interval", "1",
            ("0", "Minute1"), ("1", "Minutes5"), ("2", "Minutes15"), ("3", "Minutes30"), ("4", "Hour1"), ("5", "Day1"), ("6", "Manual"));
        sec.Fields.Add(Field("Interval", "切换间隔", "select", JsonValue.Create(interval),
            wireInt: true,
            options: [("0", "每 1 分钟"), ("1", "每 5 分钟"), ("2", "每 15 分钟"), ("3", "每 30 分钟"), ("4", "每 1 小时"), ("5", "每天"), ("6", "仅手动切换")]));
        var order = NormalizeEnum(c, "Order", "0", ("0", "Sequential"), ("1", "Random"));
        sec.Fields.Add(Field("Order", "播放顺序", "segmented", JsonValue.Create(order),
            wireInt: true,
            options: [("0", "顺序播放"), ("1", "随机播放")]));
        var fit = NormalizeEnum(c, "FitMode", "0", ("0", "CustomCrop"), ("1", "Fill"), ("2", "Contain"));
        sec.Fields.Add(Field("FitMode", "缩放适配", "segmented", JsonValue.Create(fit),
            wireInt: true,
            options: [("0", "智能裁剪"), ("1", "铺满"), ("2", "完整显示")]));
        sec.Fields.Add(Field("IsFrameless", "无边框纯图模式", "switch", JsonValue.Create(c.GetBool("IsFrameless", false))));
        sec.Fields.Add(Field("ShowCaption", "显示照片说明", "switch", JsonValue.Create(c.GetBool("ShowCaption", false))));
        sec.Fields.Add(Field("ClickToNext", "单击切换下一张", "switch", JsonValue.Create(c.GetBool("ClickToNext", true))));
        sec.Fields.Add(Field("DoubleClickToOpen", "双击查看原图", "switch", JsonValue.Create(c.GetBool("DoubleClickToOpen", true))));
    }

    private static void BuildMap(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "全景地图";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "搜索地点并拾取坐标…";

        var loc = c.Section("位置与图源");
        loc.Fields.Add(Field("LocationName", "地点名称", "text", JsonValue.Create(c.GetString("LocationName", "北京 · 故宫博物院"))));
        loc.Fields.Add(Field("LocationDescription", "地点副标题 / 地址", "text", JsonValue.Create(c.GetString("LocationDescription", ""))));
        var prov = NormalizeEnum(c, "Provider", "0", ("0", "Amap"), ("1", "AmapSatellite"), ("2", "Baidu"), ("3", "OpenStreetMap"), ("4", "CartoDark"));
        loc.Fields.Add(Field("Provider", "地图图源", "select", JsonValue.Create(prov),
            wireInt: true,
            options: [("0", "高德标准地图"), ("1", "高德卫星影像"), ("2", "百度地图"), ("3", "OpenStreetMap"), ("4", "Carto 暗黑风格")]));
        loc.Fields.Add(Field("Zoom", "缩放级别", "slider", JsonValue.Create(c.GetDouble("Zoom", 14)),
            min: 3, max: 18, step: 1, wireInt: true));
        loc.Fields.Add(Field("AutoLocate", "自动定位当前城市", "switch", JsonValue.Create(c.GetBool("AutoLocate", false))));

        var ui = c.Section("叠加元素与交互");
        ui.Fields.Add(Field("ShowPin", "显示中心标记图钉", "switch", JsonValue.Create(c.GetBool("ShowPin", true))));
        ui.Fields.Add(Field("ShowInfoPill", "显示底部地点信息胶囊", "switch", JsonValue.Create(c.GetBool("ShowInfoPill", true))));
        ui.Fields.Add(Field("ShowControls", "显示缩放控制按钮", "switch", JsonValue.Create(c.GetBool("ShowControls", true))));
        ui.Fields.Add(Field("ShowScaleBar", "显示比例尺", "switch", JsonValue.Create(c.GetBool("ShowScaleBar", true))));
        ui.Fields.Add(Field("AllowMapDrag", "允许直接拖拽平移地图", "switch", JsonValue.Create(c.GetBool("AllowMapDrag", true))));
    }

    private static void BuildHitokoto(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "一言";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "选择一言句子分类…";

        var style = c.Section("排版与外观");
        var mode = NormalizeEnum(c, "StyleMode", "0", ("0", "ModernQuote"), ("1", "PoeticCenter"), ("2", "MinimalCard"));
        style.Fields.Add(Field("StyleMode", "排版风格", "segmented", JsonValue.Create(mode),
            wireInt: true,
            options: [("0", "现代引语"), ("1", "古典居中"), ("2", "极简纯粹")]));
        style.Fields.Add(Field("IsFrameless", "无边框透明文字模式", "switch", JsonValue.Create(c.GetBool("IsFrameless", false))));
        style.Fields.Add(Field("ShowCategoryTag", "显示分类标签", "switch", JsonValue.Create(c.GetBool("ShowCategoryTag", true))));
        style.Fields.Add(Field("ShowAttribution", "显示出处与作者", "switch", JsonValue.Create(c.GetBool("ShowAttribution", true))));
        style.Fields.Add(Field("ShowLikeCount", "显示点赞数", "switch", JsonValue.Create(c.GetBool("ShowLikeCount", true))));
        style.Fields.Add(Field("AutoHideActions", "鼠标移出时隐藏操作栏", "switch", JsonValue.Create(c.GetBool("AutoHideActions", true))));
        style.Fields.Add(Field("FontSize", "正文字号（0 为自动）", "slider", JsonValue.Create(c.GetDouble("FontSize", 0)),
            min: 0, max: 32, step: 1, unit: "px", wireInt: true));

        var refresh = c.Section("刷新与长度筛选");
        refresh.Fields.Add(Field("RefreshIntervalMinutes", "自动刷新间隔（0 为手动）", "slider",
            JsonValue.Create(c.GetDouble("RefreshIntervalMinutes", 30)), min: 0, max: 180, step: 5, unit: "分钟", wireInt: true));
        refresh.Fields.Add(Field("MinLength", "最短字数", "number", JsonValue.Create(c.GetDouble("MinLength", 0)), min: 0, max: 100, step: 1, wireInt: true));
        refresh.Fields.Add(Field("MaxLength", "最长字数", "number", JsonValue.Create(c.GetDouble("MaxLength", 45)), min: 5, max: 120, step: 1, wireInt: true));
    }

    private static void BuildAudioVisualizer(SchemaContext c)
    {
        c.Category = "媒体与生活";
        c.Title = "音频律动";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "打开路径创作画板…";

        var basic = c.Section("音源与表现形态");
        basic.Fields.Add(Field("IsFrameless", "无边框悬浮模式", "switch", JsonValue.Create(c.GetBool("IsFrameless", false))));
        var src = NormalizeEnum(c, "AudioSource", "0", ("0", "SystemAudio"), ("1", "Microphone"));
        basic.Fields.Add(Field("AudioSource", "音频采集源", "segmented", JsonValue.Create(src),
            wireInt: true,
            options: [("0", "系统内录音频"), ("1", "麦克风输入")]));
        var vs = NormalizeEnum(c, "VisualizerStyle", "0", ("0", "Bars"), ("1", "Line"), ("2", "Wave"), ("3", "Dots"));
        basic.Fields.Add(Field("VisualizerStyle", "律动样式", "segmented", JsonValue.Create(vs),
            wireInt: true,
            options: [("0", "柱状图"), ("1", "线条"), ("2", "波浪"), ("3", "光点")]));
        var dir = NormalizeEnum(c, "RhythmDirection", "0", ("0", "Unidirectional"), ("1", "Bidirectional"));
        basic.Fields.Add(Field("RhythmDirection", "律动方向", "segmented", JsonValue.Create(dir),
            wireInt: true,
            options: [("0", "单向"), ("1", "双向对称")]));

        var tune = c.Section("频谱与配色");
        tune.Fields.Add(Field("BarCount", "频段数量", "slider", JsonValue.Create(c.GetDouble("BarCount", 32)),
            min: 12, max: 64, step: 2, wireInt: true));
        tune.Fields.Add(Field("StrokeWidth", "柱宽 / 线宽", "slider", JsonValue.Create(c.GetDouble("StrokeWidth", 5)),
            min: 1, max: 20, step: 0.5, unit: "px"));
        tune.Fields.Add(Field("MaxAmplitude", "最大振幅", "slider", JsonValue.Create(c.GetDouble("MaxAmplitude", 55)),
            min: 10, max: 150, step: 5, unit: "px"));
        tune.Fields.Add(Field("Sensitivity", "灵敏度倍率", "slider", JsonValue.Create(c.GetDouble("Sensitivity", 1.2)),
            min: 0.4, max: 3.0, step: 0.1));
        tune.Fields.Add(Field("Smoothing", "平滑衰减率", "slider", JsonValue.Create(c.GetDouble("Smoothing", 0.82)),
            min: 0.5, max: 0.98, step: 0.02));
        tune.Fields.Add(Field("StartColorHex", "渐变起始色", "color", JsonValue.Create(c.GetString("StartColorHex", "#00E5FF"))));
        tune.Fields.Add(Field("EndColorHex", "渐变终止色", "color", JsonValue.Create(c.GetString("EndColorHex", "#FF007F"))));
        tune.Fields.Add(Field("ShowGlow", "开启外发光效果", "switch", JsonValue.Create(c.GetBool("ShowGlow", true))));
        tune.Fields.Add(Field("ShowBaseline", "显示绘制基准线", "switch", JsonValue.Create(c.GetBool("ShowBaseline", false))));
    }

    // ==================== Utilities ====================

    private static void BuildCalculator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "计算器";
        var sec = c.Section("计算器默认行为");
        sec.Fields.Add(Field("DefaultPanelTab", "默认面板模式", "segmented",
            JsonValue.Create(c.GetString("DefaultPanelTab", "Scientific")),
            options: [("Standard", "标准"), ("Scientific", "科学"), ("Converter", "换算")]));
        sec.Fields.Add(Field("DefaultAngleMode", "三角函数单位", "segmented",
            JsonValue.Create(c.GetString("DefaultAngleMode", "DEG")),
            options: [("DEG", "角度 DEG"), ("RAD", "弧度 RAD")]));
        sec.Fields.Add(Field("DecimalPlaces", "保留小数位数", "slider", JsonValue.Create(c.GetDouble("DecimalPlaces", 6)),
            min: 0, max: 12, step: 1, wireInt: true));
        sec.Fields.Add(Field("UseThousandsSeparator", "显示千分位分隔符", "switch",
            JsonValue.Create(c.GetBool("UseThousandsSeparator", true))));
        sec.Fields.Add(Field("MaxHistoryItems", "历史记录最大条数", "slider", JsonValue.Create(c.GetDouble("MaxHistoryItems", 30)),
            min: 5, max: 100, step: 5, wireInt: true));
        sec.Fields.Add(Field("ClickHistoryToCopy", "点击历史记录直接复制结果", "switch",
            JsonValue.Create(c.GetBool("ClickHistoryToCopy", false))));
    }

    private static void BuildClipboard(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "剪贴板";
        var sec = c.Section("捕获与保留策略");
        sec.Fields.Add(Field("MaxHistoryCount", "最大历史条数", "slider", JsonValue.Create(c.GetDouble("MaxHistoryCount", 20)),
            min: 5, max: 100, step: 5, wireInt: true));
        sec.Fields.Add(Field("CaptureText", "捕获文本内容", "switch", JsonValue.Create(c.GetBool("CaptureText", true))));
        sec.Fields.Add(Field("CaptureImages", "捕获图片内容", "switch", JsonValue.Create(c.GetBool("CaptureImages", true))));
        sec.Fields.Add(Field("CaptureFiles", "捕获文件路径", "switch", JsonValue.Create(c.GetBool("CaptureFiles", true))));
        sec.Fields.Add(Field("AutoCopyOnClick", "单击条目立即复制到剪贴板", "switch", JsonValue.Create(c.GetBool("AutoCopyOnClick", true))));
    }

    private static void BuildTranslator(SchemaContext c)
    {
        c.Category = "实用工具";
        c.Title = "翻译工具";
        var sec = c.Section("引擎与语言");
        var engine = c.GetString("Engine", "Youdao");
        sec.Fields.Add(Field("Engine", "翻译引擎", "select", JsonValue.Create(engine),
            options: [("Youdao", "有道翻译"), ("Baidu", "百度翻译"), ("Google", "Google 翻译"), ("Custom", "自定义接口")]));
        sec.Fields.Add(Field("SourceLanguage", "源语言", "select", JsonValue.Create(c.GetString("SourceLanguage", "auto")),
            options: [("auto", "自动检测"), ("zh", "中文"), ("en", "英语"), ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"), ("de", "德语")]));
        sec.Fields.Add(Field("TargetLanguage", "目标语言", "select", JsonValue.Create(c.GetString("TargetLanguage", "zh")),
            options: [("zh", "中文"), ("en", "英语"), ("ja", "日语"), ("ko", "韩语"), ("fr", "法语"), ("de", "德语")]));
        sec.Fields.Add(Field("AutoTranslate", "输入停顿后自动翻译", "switch", JsonValue.Create(c.GetBool("AutoTranslate", true))));
        if (string.Equals(engine, "Baidu", StringComparison.OrdinalIgnoreCase))
        {
            sec.Fields.Add(Field("BaiduAppId", "百度翻译 App ID", "text", JsonValue.Create(c.GetString("BaiduAppId", ""))));
            sec.Fields.Add(Field("BaiduSecretKey", "百度翻译密钥", "text", JsonValue.Create(c.GetString("BaiduSecretKey", ""))));
        }
        if (string.Equals(engine, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            sec.Fields.Add(Field("CustomUrl", "自定义翻译接口地址", "text",
                JsonValue.Create(c.GetString("CustomUrl", "http://127.0.0.1:1188/translate"))));
        }
    }

    // ==================== Container ====================

    private static void BuildAggregate(SchemaContext c)
    {
        c.Category = "容器组合";
        c.Title = "聚合信息卡片";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "搜索天气城市…";

        var weather = c.Section("天气与时间");
        weather.Fields.Add(Field("City", "城市名称", "text", JsonValue.Create(c.GetString("City", "北京"))));
        weather.Fields.Add(Field("TemperatureUnit", "温度单位", "segmented",
            JsonValue.Create(c.GetString("TemperatureUnit", "celsius")),
            options: [("celsius", "摄氏度 (°C)"), ("fahrenheit", "华氏度 (°F)")]));
        weather.Fields.Add(Field("Is24Hour", "24 小时制", "switch", JsonValue.Create(c.GetBool("Is24Hour", true))));
        weather.Fields.Add(Field("ShowSeconds", "显示秒数", "switch", JsonValue.Create(c.GetBool("ShowSeconds", false))));

        var cal = c.Section("日历与间距");
        cal.Fields.Add(Field("FirstDayOfWeek", "每周起始日", "select",
            JsonValue.Create(NormalizeDayOfWeek(c, "FirstDayOfWeek", "1")),
            wireInt: true,
            options: DayOfWeekOptions()));
        cal.Fields.Add(Field("HollowTodayNumber", "今日数字镂空显示", "switch",
            JsonValue.Create(c.GetBool("HollowTodayNumber", true))));
        cal.Fields.Add(Field("Padding", "内部留白", "slider", JsonValue.Create(c.GetDouble("Padding", 14)),
            min: 4, max: 32, step: 1, unit: "px"));
    }

    private static void BuildWidgetStack(SchemaContext c)
    {
        c.Category = "容器组合";
        c.Title = "组件堆叠";
        c.HasNativeAdvanced = true;
        c.NativeAdvancedLabel = "管理堆叠内的子组件…";

        var sec = c.Section("堆叠切换交互");
        sec.Fields.Add(Field("AllowWheelSwitch", "允许鼠标滚轮切换子组件", "switch",
            JsonValue.Create(c.GetBool("AllowWheelSwitch", true))));
        sec.Fields.Add(Field("WheelSwitchOnlyOnDots", "仅在分页指示点上触发滚轮切换", "switch",
            JsonValue.Create(c.GetBool("WheelSwitchOnlyOnDots", true))));
        sec.Fields.Add(Field("AutoHideDots", "平时自动隐藏分页指示点", "switch",
            JsonValue.Create(c.GetBool("AutoHideDots", false))));
    }

    // ==================== macOS 27 Native Widgets ====================

    private static void BuildMacOSWeather(SchemaContext c, string subLower)
    {
        c.Category = "天气";
        var isSun = subLower.Contains("sunrise") || subLower.Contains("sunset");
        var isMoon = subLower.Contains("moon");
        c.Title = subLower switch
        {
            _ when subLower.Contains("dailyweather") => "每日天气预报",
            _ when subLower.Contains("forecast") => "天气预报",
            _ when subLower.Contains("details") => "详细天气信息",
            _ when isSun => "日出与日落",
            _ when isMoon => "月相",
            _ => "天气预报",
        };
        c.HasNativeAdvanced = false;

        var sec = c.Section(isSun || isMoon ? "地区" : "地区与单位");
        sec.Fields.Add(Field(
            "CityName",
            "城市名称",
            "text",
            JsonValue.Create(c.GetString("CityName", "")),
            hint: "输入城市名（如 成都、上海、Tokyo），留空则自动跟随「常规 → 默认地区」",
            placeholder: "留空跟随默认地区"));
        if (!isSun && !isMoon)
        {
            sec.Fields.Add(Field(
                "UseFahrenheit",
                "使用华氏度 (°F)",
                "switch",
                JsonValue.Create(c.GetBool("UseFahrenheit", false)),
                hint: "关闭时显示摄氏度 (°C)"));
        }
    }

    // ==================== Safe Fallback ====================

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
