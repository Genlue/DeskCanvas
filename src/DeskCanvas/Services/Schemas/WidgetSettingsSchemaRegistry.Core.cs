using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core;
using DeskCanvas.Core.Models;

namespace DeskCanvas.Services;

internal static partial class WidgetSettingsSchemaRegistry
{
    // ==================== Weather ====================

    private static void BuildWeather(SchemaContext c, string subLower)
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
            "city-search",
            JsonValue.Create(c.GetString("CityName", "")),
            hint: "搜索并选择城市（自动同步经纬度），留空则自动跟随「常规 → 默认地区」",
            placeholder: "输入城市名搜索，留空跟随默认地区"));
        if (!isSun && !isMoon)
        {
            sec.Fields.Add(Field(
                "UseFahrenheit",
                "使用华氏度 (°F)",
                "switch",
                JsonValue.Create(c.GetBool("UseFahrenheit", false)),
                hint: "关闭时显示摄氏度 (°C)"));
        }
        else
        {
            sec.Fields.Add(Field(
                "UseFahrenheit",
                "使用华氏度 (°F)",
                "switch",
                JsonValue.Create(c.GetBool("UseFahrenheit", false)),
                hint: "关闭时使用摄氏度 (°C)"));
        }
    }

    // ==================== Clock & Calendar ====================

    private static void BuildClock(SchemaContext c, string subLower)
    {
        c.Category = "时钟与日历";
        var isClockII = subLower.Contains("clockii") && !subLower.Contains("clockiii");
        var isClockIII = subLower.Contains("clockiii");
        c.Title = isClockIII ? "时钟 III"
            : isClockII ? "时钟 II"
            : "时钟 I";

        var sec = c.Section("时钟显示");
        var currentTz = c.GetString("TimeZoneId", "");
        sec.Fields.Add(Field("TimeZoneId", "时区", "select",
            JsonValue.Create(currentTz),
            options: BuildSystemTimeZoneOptions(currentTz)));
        sec.Fields.Add(Field("ShowSecondHand", "显示秒针", "switch",
            JsonValue.Create(c.GetBool("ShowSecondHand", true))));
        if (!isClockII)
        {
            // 时钟 I 只暴露秒针 / 时区；时钟 III 也按旧版仅保留秒针 / 时区。
        }
        else
        {
            sec.Fields.Add(Field("ShowDate", "显示日期", "switch",
                JsonValue.Create(c.GetBool("ShowDate", false))));
            sec.Fields.Add(Field("Use24Hours", "使用 24 小时制", "switch",
                JsonValue.Create(c.GetBool("Use24Hours", true)),
                hint: "关闭后使用 12 小时制（h:mm + AM/PM）"));
        }
    }

    private static (string Value, string Label)[] BuildSystemTimeZoneOptions(string currentTz)
    {
        var list = new List<(string Value, string Label)> { ("", "跟随系统本地时区") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };

        foreach (var tz in TimeZoneInfo.GetSystemTimeZones()
                     .OrderBy(t => t.BaseUtcOffset)
                     .ThenBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            if (seen.Add(tz.Id))
                list.Add((tz.Id, tz.DisplayName));
        }

        if (!string.IsNullOrWhiteSpace(currentTz) && seen.Add(currentTz))
            list.Add((currentTz, currentTz));

        return [.. list];
    }

    private static void BuildWorldClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "世界时钟";

        var effective = ReadEffectiveWorldCities(c);
        var cityOptions = new List<(string Value, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddOption(string name, string shortName, string tz)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(tz)) return;
            var displayName = name.Trim();
            var shortCode = string.IsNullOrWhiteSpace(shortName) ? displayName : shortName.Trim();
            var value = JsonSerializer.Serialize(new[] { displayName, shortCode, tz.Trim() });
            if (!seen.Add(value)) return;
            cityOptions.Add((value, $"{displayName}（{shortCode}）"));
        }

        foreach (var city in ReadNativeWorldCities()) AddOption(city.Name, city.Short, city.Tz);
        foreach (var city in FallbackWorldClockCities) AddOption(city.Name, city.Short, city.Tz);
        foreach (var tz in TimeZoneInfo.GetSystemTimeZones()
                     .OrderBy(t => t.BaseUtcOffset)
                     .ThenBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var cityPart = ExtractTimeZoneCityLabel(tz);
            AddOption(cityPart, BuildTimeZoneShortCode(tz, cityPart), tz.Id);
        }

        var sec = c.Section("显示城市");
        for (var i = 0; i < 4; i++)
        {
            var current = i < effective.Count ? JsonSerializer.Serialize(new[] { effective[i].Name, effective[i].Short, effective[i].Tz }) : "";
            var opts = new List<(string Value, string Label)> { ("", "（不显示）") };
            opts.AddRange(cityOptions);
            sec.Fields.Add(Field(
                $"__worldCitySlot:{i}",
                $"城市 {i + 1}",
                "select",
                JsonValue.Create(current),
                hint: i == 0 ? "默认直接采用原生「时钟」应用世界时钟的前 4 项；可在此选择并更改每个位置显示的城市" : null,
                options: [.. opts]));
        }
    }

    private static readonly (string Name, string Short, string Tz)[] FallbackWorldClockCities =
    [
        ("库比蒂诺", "CUP", "Pacific Standard Time"),
        ("东京", "东京", "Tokyo Standard Time"),
        ("悉尼", "悉尼", "AUS Eastern Standard Time"),
        ("巴黎", "巴黎", "Romance Standard Time"),
    ];

    private static List<(string Name, string Short, string Tz)> ReadNativeWorldCities()
    {
        var list = new List<(string Name, string Short, string Tz)>();
        try
        {
            var path = Path.Combine(Const.ActiveProfileFolder, "clock_state.json");
            if (!File.Exists(path)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("worldCities", out var arr)
                || arr.ValueKind != JsonValueKind.Array)
                return list;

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
        catch
        {
            // Native clock state unavailable.
        }
        return list;
    }

    private static List<(string Name, string Short, string Tz)> ReadEffectiveWorldCities(SchemaContext c)
    {
        var list = new List<(string Name, string Short, string Tz)>();
        if (c.Raw is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty("Cities", out var cities)
            && cities.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in cities.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var tz = TryGetJsonString(item, "TimeZoneId") ?? TryGetJsonString(item, "timeZoneId");
                if (string.IsNullOrWhiteSpace(tz)) continue;
                var name = TryGetJsonString(item, "DisplayName") ?? TryGetJsonString(item, "displayName");
                var shortName = TryGetJsonString(item, "ShortCode") ?? TryGetJsonString(item, "shortCode");
                if (string.IsNullOrWhiteSpace(name)) name = !string.IsNullOrWhiteSpace(shortName) ? shortName : tz;
                if (string.IsNullOrWhiteSpace(shortName)) shortName = name;
                list.Add((name.Trim(), shortName.Trim(), tz.Trim()));
            }
        }
        if (list.Count > 0) return list;

        var native = ReadNativeWorldCities();
        if (native.Count > 0) return native.Take(4).ToList();

        return [.. FallbackWorldClockCities];
    }

    private static string? TryGetJsonString(JsonElement el, string propertyName) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(propertyName, out var prop)
        && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string ExtractTimeZoneCityLabel(TimeZoneInfo tz)
    {
        var display = tz.DisplayName ?? string.Empty;
        var idx = display.LastIndexOf(')');
        var tail = idx >= 0 && idx + 1 < display.Length ? display[(idx + 1)..].Trim() : tz.Id;
        var cut = tail.IndexOfAny(['，', ',', '；', ';']);
        if (cut > 0) tail = tail[..cut].Trim();
        if (string.IsNullOrWhiteSpace(tail)) tail = tz.Id;
        return tail;
    }

    private static string BuildTimeZoneShortCode(TimeZoneInfo tz, string cityLabel)
    {
        var words = (tz.StandardName ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 0)
            .ToArray();
        if (words.Length >= 2)
        {
            var code = new string(words.Select(w => char.ToUpperInvariant(w[0])).Take(4).ToArray());
            if (code.Length >= 2) return code;
        }
        var compact = new string(cityLabel.Where(char.IsLetter).ToArray());
        if (compact.Length == 0) return "TZ";
        return compact.Length <= 3 ? compact.ToUpperInvariant() : compact[..3].ToUpperInvariant();
    }

    private static void BuildCalendar(SchemaContext c, string subLower)
    {
        c.Category = "时钟与日历";
        c.Title = subLower.Contains("day") ? "日历 · 今日日期"
            : subLower.Contains("schedule") ? "日历 · 日程"
            : subLower.Contains("list") ? "日历 · 列表"
            : "日历 · 月视图";
        var sec = c.Section("日历显示");
        sec.Fields.Add(Field("ShowLunar", "显示农历与节气", "switch",
            JsonValue.Create(c.GetBool("ShowLunar", true))));
        if (subLower.Contains("month"))
        {
            var firstDay = c.GetString("FirstDayOfWeek", "Sunday");
            if (!string.Equals(firstDay, "Monday", StringComparison.OrdinalIgnoreCase))
                firstDay = "Sunday";
            sec.Fields.Add(Field("FirstDayOfWeek", "每周起始日", "segmented", JsonValue.Create(firstDay),
                options: [("Sunday", "周日"), ("Monday", "周一")]));
            sec.Fields.Add(Field("HollowTodayNumber", "今日数字镂空", "switch",
                JsonValue.Create(c.GetBool("HollowTodayNumber", true)),
                hint: "开启后今日数字从标记圆盘中镂空；关闭则在圆盘上直接绘制数字"));
        }
    }

    private static void BuildTimeProgress(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "时间进度";

        var mode = NormalizeEnum(c, "Mode", "0", ("0", "Year"), ("1", "Month"), ("2", "Week"), ("3", "Day"), ("4", "Life"));
        var sec = c.Section("进度维度");
        sec.Fields.Add(Field("Mode", "统计周期", "select", JsonValue.Create(mode),
            wireInt: true,
            options: [("0", "今年进度"), ("1", "本月进度"), ("2", "本周进度"), ("3", "今日进度"), ("4", "人生进度")]));
        if (mode == "3")
        {
            var dg = NormalizeEnum(c, "DayGranularity", "0", ("0", "Minutes10"), ("1", "Minutes15"), ("2", "Minutes30"), ("3", "Hour1"), ("4", "Minutes5"));
            sec.Fields.Add(Field("DayGranularity", "每日点阵粒度", "select", JsonValue.Create(dg),
                wireInt: true,
                options:
                [
                    ("0", "每 10 分钟一点"),
                    ("1", "每 15 分钟一点"),
                    ("2", "每 30 分钟一点"),
                    ("3", "每 1 小时一点"),
                    ("4", "每 5 分钟一点（288 点）"),
                ]));
        }
        if (mode == "4")
        {
            sec.Fields.Add(Field("BirthDate", "出生日期", "text", JsonValue.Create(c.GetString("BirthDate", "")),
                placeholder: "YYYY-MM-DD，例如 2002-05-01"));
            sec.Fields.Add(Field("LifeExpectancyYears", "预期寿命（岁）", "number",
                JsonValue.Create(c.GetDouble("LifeExpectancyYears", 80)), min: 10, max: 150, step: 1, wireInt: true));
        }
        sec.Fields.Add(Field("CustomTitle", "自定义标题", "text", JsonValue.Create(c.GetString("CustomTitle", "")),
            placeholder: "留空使用默认标题"));

        var style = c.Section("外观与显示");
        var shape = NormalizeEnum(c, "DotShape", "0", ("0", "Circle"), ("1", "Square"), ("2", "RoundedSquare"), ("3", "Squircle"));
        style.Fields.Add(Field("DotShape", "刻度点形状", "segmented", JsonValue.Create(shape),
            wireInt: true,
            options: [("0", "圆形"), ("1", "方形"), ("2", "圆角方块"), ("3", "超椭圆 (Squircle)")]));
        style.Fields.Add(Field("ShowHeader", "显示顶部标题", "switch", JsonValue.Create(c.GetBool("ShowHeader", true))));
        style.Fields.Add(Field("ShowPercentage", "显示进度百分比", "switch", JsonValue.Create(c.GetBool("ShowPercentage", true))));
        style.Fields.Add(Field("ShowCount", "显示已过 / 总计数", "switch", JsonValue.Create(c.GetBool("ShowCount", true))));

        var colorSec = c.Section("配色设置");
        var theme = NormalizeEnum(c, "ColorTheme", "0",
            ("0", "Default"), ("1", "Ocean"), ("2", "Sunset"), ("3", "Lavender"),
            ("4", "Mint"), ("5", "Rose"), ("6", "Custom"));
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

        colorSec.Fields.Add(Field("FollowAccentColor", "跟随系统强调色", "switch",
            JsonValue.Create(c.GetBool("FollowAccentColor", false)),
            hint: "开启后已过刻度使用当前主题强调色（彩色主题下为活力绿）"));
        colorSec.Fields.Add(Field("PassedColorHex", "已过刻度与进度条", "color",
            JsonValue.Create(c.GetString("PassedColorHex", "#30D158")),
            hint: "修改任一颜色会自动切换配色方案为「自定义颜色」"));
        colorSec.Fields.Add(Field("CurrentColorHex", "当前刻度高亮", "color",
            JsonValue.Create(c.GetString("CurrentColorHex", "#FF375F"))));
        colorSec.Fields.Add(Field("RemainingColorHex", "未到刻度颜色", "color",
            JsonValue.Create(c.GetString("RemainingColorHex", "#48484A"))));
        colorSec.Fields.Add(Field("RemainingOpacityPercent", "未到刻度不透明度", "slider",
            JsonValue.Create(c.GetDouble("RemainingOpacityPercent", 100)), min: 0, max: 100, step: 5, unit: "%", wireInt: true));

        colorSec.Fields.Add(Field("ApplyColorInGlass", "玻璃模式保留配色", "switch",
            JsonValue.Create(c.GetBool("ApplyColorInGlass", false)),
            hint: "开启后，在清透或着色液态玻璃模式下也保留所选刻度颜色"));
    }

    // ==================== Productivity ====================

    private static void BuildNotes(SchemaContext c, string subLower)
    {
        c.Category = "任务效率";
        c.Title = subLower.Contains("single") ? "备忘录 · 单条" : "备忘录 · 文件夹";
        var sec = c.Section("备忘录显示");
        var currentFolder = c.GetString("FolderName", "");
        sec.Fields.Add(Field("FolderName", "显示的分组名称", "select",
            JsonValue.Create(currentFolder),
            hint: "自动读取备忘录应用中的分组，选择「全部 / 默认」显示全部备忘录",
            options: BuildNoteFolderOptions(currentFolder)));
    }

    private static (string Value, string Label)[] BuildNoteFolderOptions(string currentFolder)
    {
        var list = new List<(string Value, string Label)> { ("", "全部 / 默认") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };

        try
        {
            var notesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DeskCanvasNotes");
            if (Directory.Exists(notesDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(notesDir))
                {
                    var name = Path.GetFileName(dir);
                    if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith(".", StringComparison.Ordinal) && seen.Add(name))
                        list.Add((name, name));
                }

                var metaPath = Path.Combine(notesDir, ".deskcanvas-notes-meta.json");
                if (File.Exists(metaPath))
                {
                    var root = JsonNode.Parse(File.ReadAllText(metaPath)) as JsonObject;
                    if (root?["groups"] is JsonArray groups)
                    {
                        foreach (var g in groups)
                        {
                            var name = g?.GetValue<string>()?.Trim();
                            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                                list.Add((name, name));
                        }
                    }
                    if (root?["noteGroups"] is JsonObject noteGroups)
                    {
                        foreach (var kv in noteGroups)
                        {
                            var name = kv.Value?.GetValue<string>()?.Trim();
                            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                                list.Add((name, name));
                        }
                    }
                }
            }
        }
        catch
        {
            // Keep default option when notes folder cannot be read.
        }

        if (!string.IsNullOrWhiteSpace(currentFolder) && seen.Add(currentFolder))
            list.Add((currentFolder, currentFolder));

        return [.. list];
    }

    private static void BuildReminders(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "提醒事项";
        var sec = c.Section("列表显示");
        var currentList = c.GetString("ListTitle", "");
        sec.Fields.Add(Field("ListTitle", "显示列表名称", "select",
            JsonValue.Create(currentList),
            hint: "自动读取提醒事项应用中的列表",
            options: BuildReminderListOptions(currentList)));
        sec.Fields.Add(Field("ShowCompleted", "显示已完成事项", "switch",
            JsonValue.Create(c.GetBool("ShowCompleted", false))));
    }

    private static (string Value, string Label)[] BuildReminderListOptions(string currentList)
    {
        var list = new List<(string Value, string Label)> { ("", "全部 / 默认") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };

        try
        {
            var path = Const.RemindersFile;
            if (File.Exists(path))
            {
                var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (root?["lists"] is JsonArray lists)
                {
                    foreach (var item in lists.OfType<JsonObject>())
                    {
                        var name = item["name"]?.GetValue<string>()?.Trim();
                        if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                            list.Add((name, name));
                    }
                }
            }
        }
        catch
        {
            // Keep default option when reminders file cannot be read.
        }

        if (!string.IsNullOrWhiteSpace(currentList) && seen.Add(currentList))
            list.Add((currentList, currentList));

        return [.. list];
    }

    private static void BuildTimetable(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "课程表";
        c.HasNativeAdvanced = false;

        var sec = c.Section("小组件显示");
        sec.Fields.Add(Field("ShowRoom", "显示上课教室", "switch", JsonValue.Create(c.GetBool("ShowRoom", true))));
        sec.Fields.Add(Field("ShowTeacher", "显示任课教师", "switch", JsonValue.Create(c.GetBool("ShowTeacher", false))));
        sec.Fields.Add(Field("ShowWeekend", "显示周末", "switch", JsonValue.Create(c.GetBool("ShowWeekend", true)),
            hint: "关闭后周六、周日的课程不再出现在列表与后续日程中"));
    }

    // ==================== System Status ====================

    private static void BuildBatteries(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "电池电量";
        c.HasNativeAdvanced = false;

        var sec = c.Section("电量显示");
        sec.Fields.Add(Field("ShowPeripherals", "显示蓝牙外设电量", "switch", JsonValue.Create(c.GetBool("ShowPeripherals", true))));
        sec.Fields.Add(Field("ShowPercentage", "显示电量百分比数字", "switch", JsonValue.Create(c.GetBool("ShowPercentage", true))));
        sec.Fields.Add(Field("ShowRemainingTime", "显示预计剩余时间", "switch", JsonValue.Create(c.GetBool("ShowRemainingTime", true))));
        sec.Fields.Add(Field("ShowPercentageInSmallSingle", "小尺寸单设备显示大号百分比", "switch", JsonValue.Create(c.GetBool("ShowPercentageInSmallSingle", true))));

        var devSec = c.Section("设备详情");
        devSec.Fields.Add(Field("refreshDevices", "刷新设备列表", "action",
            JsonValue.Create(""),
            hint: "重新扫描主机电池与已连接的蓝牙外设"));
        var overridesValue = c.Raw is { ValueKind: JsonValueKind.Object } rawObj
            && rawObj.TryGetProperty("DeviceTypeOverrides", out var ov)
            && ov.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(ov.GetRawText())
                : new JsonObject();
        devSec.Fields.Add(Field("DeviceTypeOverrides", "设备类型覆盖", "device-overrides",
            overridesValue,
            hint: "按设备名称覆盖自动识别的图标类型（例如把某个耳机识别为手柄）；留空则使用自动识别",
            options:
            [
                ("0", "笔记本电脑"),
                ("1", "耳机"),
                ("2", "鼠标"),
                ("3", "键盘"),
                ("4", "游戏手柄"),
                ("5", "手机"),
                ("6", "其他"),
            ]));
    }

    private static void BuildMultiDashboard(SchemaContext c)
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

    private static void BuildStorage(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "磁盘存储";
        c.HasNativeAdvanced = false;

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

        AddPerDriveVisibilityFields(c);
    }

    private static void AddPerDriveVisibilityFields(SchemaContext c)
    {
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (c.Raw is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty("HiddenDrives", out var hiddenProp) &&
            hiddenProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in hiddenProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var key = item.GetString()?.Trim().TrimEnd('\\', '/').ToUpperInvariant();
                    if (!string.IsNullOrEmpty(key)) hidden.Add(key);
                }
            }
        }

        string systemRoot = string.Empty;
        try { systemRoot = (Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty).TrimEnd('\\', '/'); } catch { }

        var readyDrives = new List<(string Key, string Label, string Hint, int SortOrder)>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network))
                        continue;
                    if (!d.IsReady)
                        continue;
                    var total = d.TotalSize;
                    if (total <= 0)
                        continue;
                    var free = Math.Clamp(d.AvailableFreeSpace, 0L, total);
                    var key = d.Name.Trim().TrimEnd('\\', '/').ToUpperInvariant();
                    var isSystem = !string.IsNullOrEmpty(systemRoot) &&
                                   string.Equals(key, systemRoot, StringComparison.OrdinalIgnoreCase);
                    var kindLabel = isSystem
                        ? "系统"
                        : d.DriveType switch
                        {
                            DriveType.Removable => "可移动磁盘",
                            DriveType.Network => "网络磁盘",
                            _ => "本地磁盘",
                        };
                    var vol = string.IsNullOrWhiteSpace(d.VolumeLabel) ? kindLabel : d.VolumeLabel.Trim();
                    var fmt = string.IsNullOrWhiteSpace(d.DriveFormat) ? string.Empty : d.DriveFormat.Trim().ToUpperInvariant();
                    var hintParts = new List<string> { kindLabel };
                    if (!string.IsNullOrEmpty(fmt)) hintParts.Add(fmt);
                    hintParts.Add($"{FormatDriveBytes(free)} 可用 / {FormatDriveBytes(total)}");
                    var order = isSystem ? 0 : d.DriveType switch
                    {
                        DriveType.Fixed => 1,
                        DriveType.Removable => 2,
                        _ => 3,
                    };
                    readyDrives.Add((key, $"显示 {key} {vol}", string.Join(" · ", hintParts), order));
                }
                catch
                {
                    // Skip unavailable or unauthorized drives.
                }
            }
        }
        catch
        {
            return;
        }

        if (readyDrives.Count == 0) return;

        var perDriveSec = c.Section("各驱动器显示");
        foreach (var d in readyDrives.OrderBy(x => x.SortOrder).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            perDriveSec.Fields.Add(Field(
                $"__showDrive:{d.Key}",
                d.Label,
                "switch",
                JsonValue.Create(!hidden.Contains(d.Key)),
                hint: d.Hint));
        }
    }

    private static string FormatDriveBytes(long bytes)
    {
        if (bytes <= 0) return "0 GB";
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;
        if (bytes >= tb)
        {
            var val = bytes / tb;
            return val >= 10 ? $"{val:0.#} TB" : $"{val:0.##} TB";
        }
        if (bytes >= gb)
        {
            var val = bytes / gb;
            return val >= 100 ? $"{val:0} GB" : $"{val:0.#} GB";
        }
        if (bytes >= mb)
            return $"{bytes / mb:0} MB";
        return "< 1 MB";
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
}
