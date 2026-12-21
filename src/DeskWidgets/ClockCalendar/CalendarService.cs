using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core;

namespace DeskWidgets.Services;

public enum CalendarEventKind
{
    Standard,
    HolidayOrSolarTerm,
    Birthday,
}

public sealed record CalendarEvent(
    string Id,
    string Title,
    DateTime Start,
    DateTime End,
    bool IsAllDay,
    string AccentHex,
    CalendarEventKind Kind = CalendarEventKind.Standard,
    string? CalendarName = null,
    string? SourceUid = null);

/// <summary>
/// Pluggable calendar/schedule backend interface reserved for DeskCanvas's upcoming
/// native Calendar suite (local store + CalDAV sync).
/// </summary>
public interface IMacOSCalendarEventProvider
{
    string ProviderId { get; }
    Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTime startLocal, DateTime endLocal, CancellationToken ct = default);
    event EventHandler? EventsChanged;
}

public static class CalendarEventRegistry
{
    private static readonly object Gate = new();
    private static readonly List<IMacOSCalendarEventProvider> Providers =
    [
        new LocalJsonCalendarProvider(),
        new ChineseSolarTermProvider(),
    ];

    public static event EventHandler? AnyProviderChanged;

    static CalendarEventRegistry()
    {
        foreach (var p in Providers)
            p.EventsChanged += OnProviderChanged;
    }

    public static void RegisterProvider(IMacOSCalendarEventProvider provider)
    {
        lock (Gate)
        {
            if (Providers.Any(p => string.Equals(p.ProviderId, provider.ProviderId, StringComparison.OrdinalIgnoreCase)))
                return;
            Providers.Add(provider);
            provider.EventsChanged += OnProviderChanged;
        }
        AnyProviderChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void UnregisterProvider(string providerId)
    {
        lock (Gate)
        {
            var idx = Providers.FindIndex(p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                Providers[idx].EventsChanged -= OnProviderChanged;
                Providers.RemoveAt(idx);
            }
        }
        AnyProviderChanged?.Invoke(null, EventArgs.Empty);
    }

    public static async Task<IReadOnlyList<CalendarEvent>> QueryRangeAsync(DateTime startLocal, DateTime endLocal, CancellationToken ct = default)
    {
        IMacOSCalendarEventProvider[] snapshot;
        lock (Gate) snapshot = [.. Providers];

        var all = new List<CalendarEvent>();
        foreach (var provider in snapshot)
        {
            try
            {
                var items = await provider.GetEventsAsync(startLocal, endLocal, ct);
                all.AddRange(items);
            }
            catch
            {
                // Isolate provider failures.
            }
        }

        return all
            .OrderBy(e => e.Start.Date)
            .ThenByDescending(e => e.IsAllDay)
            .ThenBy(e => e.Start)
            .ToList();
    }

    private static void OnProviderChanged(object? sender, EventArgs e)
    {
        AnyProviderChanged?.Invoke(sender, e);
    }
}

/// <summary>
/// Local JSON calendar store (calendar_events.json inside DeskCanvas ActiveProfileFolder),
/// ready to be populated by the upcoming built-in Calendar app or CalDAV bridge.
/// </summary>
internal sealed class LocalJsonCalendarProvider : IMacOSCalendarEventProvider
{
    public string ProviderId => "deskcanvas.local.json";
    public event EventHandler? EventsChanged;

    public static string StorePath => Path.Combine(Const.ActiveProfileFolder, "calendar_events.json");

    public Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTime startLocal, DateTime endLocal, CancellationToken ct = default)
    {
        var path = StorePath;
        if (!File.Exists(path))
            return Task.FromResult<IReadOnlyList<CalendarEvent>>([]);

        try
        {
            var json = File.ReadAllText(path);
            var node = JsonNode.Parse(json);
            JsonArray? arr = node as JsonArray ?? (node as JsonObject)?["events"] as JsonArray;
            if (arr == null)
                return Task.FromResult<IReadOnlyList<CalendarEvent>>([]);

            var result = new List<CalendarEvent>();
            var idx = 0;
            foreach (var entry in arr)
            {
                if (entry is not JsonObject obj) continue;
                var title = obj["title"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(title)) continue;

                if (!DateTime.TryParse(obj["start"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var start))
                    continue;
                if (!DateTime.TryParse(obj["end"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var end))
                    end = start.AddHours(1);

                if (end < startLocal || start > endLocal) continue;

                var isAllDay = obj["isAllDay"]?.GetValue<bool>() ?? false;
                var accent = obj["accentHex"]?.GetValue<string>() ?? "#007AFF";
                var id = obj["id"]?.GetValue<string>() ?? $"local-{idx}";
                var calName = obj["calendarName"]?.GetValue<string>();
                result.Add(new CalendarEvent(id, title, start, end, isAllDay, accent, CalendarEventKind.Standard, calName));
                idx++;
            }
            return Task.FromResult<IReadOnlyList<CalendarEvent>>(result);
        }
        catch
        {
            return Task.FromResult<IReadOnlyList<CalendarEvent>>([]);
        }
    }

    internal void NotifyChanged() => EventsChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Built-in Chinese Solar Terms &amp; statutory holiday overlay matching macOS zh-Hans Calendar
/// (purple star badge pills such as "冬至 全天").
/// </summary>
internal sealed class ChineseSolarTermProvider : IMacOSCalendarEventProvider
{
    public string ProviderId => "deskcanvas.chinese.solarterms";
    public event EventHandler? EventsChanged { add { } remove { } }

    // Astronomical mean solar term days for 2000-2099 (accurate within +-1 day)
    private static readonly (int Month, int Day, string Name)[] FixedSolarTerms =
    [
        (1, 1, "元旦"),
        (1, 5, "小寒"),
        (1, 20, "大寒"),
        (2, 4, "立春"),
        (2, 19, "雨水"),
        (3, 5, "惊蛰"),
        (3, 20, "春分"),
        (4, 4, "清明"),
        (4, 20, "谷雨"),
        (5, 1, "劳动节"),
        (5, 5, "立夏"),
        (5, 21, "小满"),
        (6, 5, "芒种"),
        (6, 21, "夏至"),
        (7, 7, "小暑"),
        (7, 22, "大暑"),
        (8, 7, "立秋"),
        (8, 23, "处暑"),
        (9, 7, "白露"),
        (9, 23, "秋分"),
        (10, 1, "国庆节"),
        (10, 8, "寒露"),
        (10, 23, "霜降"),
        (11, 7, "立冬"),
        (11, 22, "小雪"),
        (12, 7, "大雪"),
        (12, 22, "冬至"),
    ];

    public Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTime startLocal, DateTime endLocal, CancellationToken ct = default)
    {
        var list = new List<CalendarEvent>();
        for (var year = startLocal.Year; year <= endLocal.Year; year++)
        {
            foreach (var (m, d, name) in FixedSolarTerms)
            {
                var dt = new DateTime(year, m, d);
                if (dt >= startLocal.Date && dt <= endLocal.Date)
                {
                    list.Add(new CalendarEvent(
                        Id: $"st-{year}-{m}-{d}",
                        Title: name,
                        Start: dt,
                        End: dt.AddDays(1),
                        IsAllDay: true,
                        AccentHex: "#AF52DE",
                        Kind: CalendarEventKind.HolidayOrSolarTerm,
                        CalendarName: "中国节假日"));
                }
            }
        }
        return Task.FromResult<IReadOnlyList<CalendarEvent>>(list);
    }
}

internal static class ChineseLunarHelper
{
    private static readonly ChineseLunisolarCalendar Cal = new();

    private static readonly string[] MonthNames =
        ["", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月"];

    private static readonly string[] DayNames =
    [
        "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
    ];

    private static readonly string[] WeekdayShort = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
    private static readonly string[] WeekdayFull = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];

    public static string FormatShortWeekday(DateTime date) => WeekdayShort[(int)date.DayOfWeek];
    public static string FormatFullWeekday(DateTime date) => WeekdayFull[(int)date.DayOfWeek];

    public static string FormatLunarMonthDay(DateTime date)
    {
        try
        {
            var y = Cal.GetYear(date);
            var m = Cal.GetMonth(date);
            var d = Cal.GetDayOfMonth(date);
            var leap = Cal.GetLeapMonth(y);
            var isLeap = leap > 0 && m == leap;
            if (leap > 0 && m >= leap) m--;
            var mStr = m >= 1 && m < MonthNames.Length ? MonthNames[m] : $"{m}月";
            var dStr = d >= 1 && d < DayNames.Length ? DayNames[d] : $"初{d}";
            return isLeap ? $"闰{mStr}{dStr}" : $"{mStr}{dStr}";
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string FormatLunarDayOnly(DateTime date)
    {
        try
        {
            var d = Cal.GetDayOfMonth(date);
            return d >= 1 && d < DayNames.Length ? DayNames[d] : $"初{d}";
        }
        catch
        {
            return string.Empty;
        }
    }
}
