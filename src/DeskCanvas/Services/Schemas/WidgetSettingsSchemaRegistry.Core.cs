using System.Text.Json;
using System.Text.Json.Nodes;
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

    private static void BuildWorldClock(SchemaContext c)
    {
        c.Category = "时钟与日历";
        c.Title = "世界时钟";
        var sec = c.Section("说明");
        sec.Fields.Add(Field("_info", "城市管理", "text",
            JsonValue.Create("点击桌面世界时钟组件可打开时钟应用管理城市"),
            hint: "当前展示库比蒂诺、东京、悉尼、巴黎四个城市"));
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

    // ==================== Productivity ====================

    private static void BuildNotes(SchemaContext c, string subLower)
    {
        c.Category = "任务效率";
        c.Title = subLower.Contains("single") ? "备忘录 · 单条" : "备忘录 · 文件夹";
        var sec = c.Section("备忘录显示");
        sec.Fields.Add(Field("FolderName", "显示的分组名称", "text",
            JsonValue.Create(c.GetString("FolderName", "备忘录")),
            hint: "填写备忘录应用中的分组名，留空默认显示全部备忘录"));
    }

    private static void BuildReminders(SchemaContext c)
    {
        c.Category = "任务效率";
        c.Title = "提醒事项";
        var sec = c.Section("列表显示");
        sec.Fields.Add(Field("ListTitle", "显示列表名称", "text",
            JsonValue.Create(c.GetString("ListTitle", "提醒事项"))));
        sec.Fields.Add(Field("ShowCompleted", "显示已完成事项", "switch",
            JsonValue.Create(c.GetBool("ShowCompleted", false))));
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

    // ==================== System Status ====================

    private static void BuildBatteries(SchemaContext c)
    {
        c.Category = "系统状态";
        c.Title = "电池电量";
        c.HasNativeAdvanced = false;

        var sec = c.Section("电量显示");
        sec.Fields.Add(Field("ShowPeripherals", "显示蓝牙外设电量", "switch", JsonValue.Create(c.GetBool("ShowPeripherals", true))));
        sec.Fields.Add(Field("ShowPercentageInSmallSingle", "小尺寸单设备显示大号百分比", "switch", JsonValue.Create(c.GetBool("ShowPercentageInSmallSingle", true))));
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
