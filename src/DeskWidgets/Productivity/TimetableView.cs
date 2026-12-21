using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// Multi-size Timetable widget ("课程表", 2×2 / 4×2 / 4×4 / 4×8).
/// Live syncs with <c>timetable.json</c> shared with the Schedule app.
/// </summary>
public sealed class TimetableView : FixedWidgetBase<TimetableModel>
{
    public override string? LinkedNativeAppId => "schedule";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4), (4, 8)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private TimetableModel model => Model;
    private bool attached => IsAttached;
    private bool disposed => IsDisposed;

    private sealed record PeriodDef(string Label, string Start, string End);
    private sealed record CourseItem(
        string Name,
        string Room,
        string Teacher,
        Color Accent,
        int Day,
        int StartPeriod,
        int EndPeriod,
        string StartTime,
        string EndTime,
        string WeeksRule);

    private FileSystemWatcher? watcher;
    private string scheduleName = "课程表";
    private int currentWeek = 1;
    private int totalWeeks = 18;
    private DateTime lastLoadedDate = DateTime.Today;
    private List<CourseItem> allCourses = [];

    private static readonly string[] WeekdayNames = ["", "周一", "周二", "周三", "周四", "周五", "周六", "周日"];

    public TimetableView() : this(new TimetableModel(), null) { }

    public TimetableView(TimetableModel model, IWidgetSession? session = null) : base(model, session)
    {
        RegisterTimer(TimeSpan.FromSeconds(30), () =>
        {
            if (DateTime.Today != lastLoadedDate)
                LoadTimetable();
            InvalidateVisual();
        });
    }

    private static string ResolveTimetableFile()
    {
        var inCurrent = Path.Combine(Const.CurrentFolder, "timetable.json");
        return File.Exists(inCurrent) ? inCurrent : Const.TimetableFile;
    }

    protected override void OnAttached()
    {
        LoadTimetable();
        SetupWatcher();
    }

    protected override void OnDetached() => DisposeWatcher();

    protected override void OnModelUpdated(TimetableModel previous, TimetableModel current, WidgetLayout layout) => LoadTimetable();

    protected override void OnDispose() => DisposeWatcher();

    private void SetupWatcher()
    {
        DisposeWatcher();
        try
        {
            var path = ResolveTimetableFile();
            var dir = Path.GetDirectoryName(path);
            var file = Path.GetFileName(path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || string.IsNullOrEmpty(file)) return;

            watcher = new FileSystemWatcher(dir, file)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler handler = (_, _) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!disposed && attached)
                    {
                        LoadTimetable();
                        InvalidateVisual();
                    }
                });
            };
            watcher.Changed += handler;
            watcher.Created += handler;
            watcher.Renamed += (_, _) => handler(this, new FileSystemEventArgs(WatcherChangeTypes.Changed, dir, file));
        }
        catch { }
    }

    private void DisposeWatcher()
    {
        if (watcher == null) return;
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch { }
        watcher = null;
    }



    private void LoadTimetable()
    {
        var items = new List<CourseItem>();
        try
        {
            lastLoadedDate = DateTime.Today;
            var path = ResolveTimetableFile();
            if (!File.Exists(path))
            {
                allCourses = items;
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            scheduleName = TryGetString(root, "Name", "name") ?? "课程表";
            totalWeeks = Math.Max(1, TryGetInt(root, "TotalWeeks", "totalWeeks", 18));
            var overrideWeek = TryGetInt(root, "CurrentWeekOverride", "currentWeekOverride", 0);
            var startDateStr = TryGetString(root, "StartDate", "startDate");

            currentWeek = ComputeCurrentWeek(startDateStr, totalWeeks, overrideWeek);

            var periods = new List<PeriodDef>();
            if (TryGetArray(root, "Periods", "periods", out var pArr))
            {
                foreach (var p in pArr.EnumerateArray())
                {
                    periods.Add(new PeriodDef(
                        TryGetString(p, "Label", "label") ?? "",
                        TryGetString(p, "Start", "start") ?? "",
                        TryGetString(p, "End", "end") ?? ""));
                }
            }

            if (TryGetArray(root, "Courses", "courses", out var cArr))
            {
                var fallbackPalette = new[] { "#007AFF", "#34C759", "#FF9500", "#AF52DE", "#FF3B30", "#5AC8FA", "#5856D6" };
                int cIdx = 0;
                foreach (var c in cArr.EnumerateArray())
                {
                    var name = TryGetString(c, "Name", "name") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var room = TryGetString(c, "Room", "room") ?? string.Empty;
                    var teacher = TryGetString(c, "Teacher", "teacher") ?? string.Empty;
                    var colorHex = TryGetString(c, "Color", "color");
                    if (string.IsNullOrWhiteSpace(colorHex) || !Color.TryParse(colorHex, out var accent))
                        accent = Color.Parse(fallbackPalette[cIdx % fallbackPalette.Length]);
                    cIdx++;

                    if (!TryGetArray(c, "Entries", "entries", out var eArr)) continue;
                    foreach (var ent in eArr.EnumerateArray())
                    {
                        var day = TryGetInt(ent, "Day", "day", 0);
                        if (day is < 1 or > 7) continue;
                        var weeksRule = TryGetString(ent, "Weeks", "weeks") ?? string.Empty;

                        int minP = 99, maxP = 0;
                        if (TryGetArray(ent, "Periods", "periods", out var epArr))
                        {
                            foreach (var ep in epArr.EnumerateArray())
                            {
                                if (ep.TryGetInt32(out var pv) && pv >= 1)
                                {
                                    if (pv < minP) minP = pv;
                                    if (pv > maxP) maxP = pv;
                                }
                            }
                        }
                        if (maxP == 0) continue;

                        var st = minP - 1 < periods.Count ? periods[minP - 1].Start : $"第{minP}节";
                        var et = maxP - 1 < periods.Count ? periods[maxP - 1].End : $"第{maxP}节";
                        items.Add(new CourseItem(name, room, teacher, accent, day, minP, maxP, st, et, weeksRule));
                    }
                }
            }
        }
        catch { }

        items.Sort((a, b) => a.Day != b.Day ? a.Day.CompareTo(b.Day) : a.StartPeriod.CompareTo(b.StartPeriod));
        allCourses = items;
    }

    private static int ComputeCurrentWeek(string? startDateStr, int total, int overrideWeek)
    {
        if (overrideWeek > 0) return Math.Clamp(overrideWeek, 1, total);
        if (!string.IsNullOrWhiteSpace(startDateStr) &&
            DateTime.TryParse(startDateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
        {
            var diff = (int)(DateTime.Today - start.Date).TotalDays;
            if (diff >= 0) return Math.Clamp(diff / 7 + 1, 1, total);
        }
        return 1;
    }

    private static bool WeekMatches(string rule, int week)
    {
        var trimmed = rule.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || trimmed is "*" or "全周"
            || trimmed.Equals("all", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var raw in trimmed.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            var odd = t.Contains('单') || t.EndsWith('o') || t.EndsWith('O');
            var even = t.Contains('双') || t.EndsWith('e') || t.EndsWith('E');
            var cleaned = new string(t.Where(ch => char.IsAsciiDigit(ch) || ch == '-').ToArray());
            var dash = cleaned.IndexOf('-');
            if (dash > 0 &&
                int.TryParse(cleaned[..dash], out var lo) &&
                int.TryParse(cleaned[(dash + 1)..], out var hi))
            {
                if (week >= lo && week <= hi)
                {
                    if (odd && week % 2 == 0) continue;
                    if (even && week % 2 != 0) continue;
                    return true;
                }
            }
            else if (int.TryParse(cleaned, out var single) && single == week)
            {
                return true;
            }
        }
        return false;
    }

    private static string? TryGetString(JsonElement el, string pascal, string camel)
    {
        if (el.TryGetProperty(pascal, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString();
        if (el.TryGetProperty(camel, out v) && v.ValueKind == JsonValueKind.String) return v.GetString();
        return null;
    }

    private static int TryGetInt(JsonElement el, string pascal, string camel, int fallback)
    {
        if (el.TryGetProperty(pascal, out var v) && v.TryGetInt32(out var i)) return i;
        if (el.TryGetProperty(camel, out v) && v.TryGetInt32(out i)) return i;
        return fallback;
    }

    private static bool TryGetArray(JsonElement el, string pascal, string camel, out JsonElement arr)
    {
        if (el.TryGetProperty(pascal, out arr) && arr.ValueKind == JsonValueKind.Array) return true;
        if (el.TryGetProperty(camel, out arr) && arr.ValueKind == JsonValueKind.Array) return true;
        arr = default;
        return false;
    }

    private static int TodayDayOfWeek1To7()
    {
        var dow = (int)DateTime.Today.DayOfWeek;
        return dow == 0 ? 7 : dow;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        var full = mode == VisualMode.FullColor;
        if (full)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var ink = full ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var sec = full ? WidgetHelper.FullColorSecondaryInk(isDark) : WidgetHelper.WithAlpha(monoFg, 0.64);
        var sep = full ? (isDark ? Color.Parse("#38383A") : Color.Parse("#E5E5EA")) : WidgetHelper.WithAlpha(monoFg, 0.22);
        var accentBlue = full ? WidgetHelper.FullColorAccentBlue(isDark) : monoFg;
        var red = full ? WidgetHelper.FullColorAccentRed(isDark) : monoFg;

        var todayDow = TodayDayOfWeek1To7();
        var todayItems = GetCoursesForDayOffset(todayDow, 0, out _, out _);

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, todayDow, todayItems, full, ink, sec, red);
                break;
            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, todayDow, todayItems, full, ink, sec, sep, accentBlue, red);
                break;
            case DiscreteSize.Large4x4:
                RenderLarge4x4(context, w, h, todayDow, todayItems, full, ink, sec, sep, accentBlue, red);
                break;
            default:
                RenderExtraLarge4x8(context, w, h, todayDow, todayItems, full, ink, sec, sep, accentBlue, red);
                break;
        }
    }

    private void RenderSmall2x2(
        DrawingContext ctx, double w, double h, int todayDow, List<CourseItem> todayItems,
        bool full, Color ink, Color sec, Color red)
    {
        var pad = Math.Clamp(w * 0.085, 11, 16);
        var y = pad;

        DrawText(ctx, $"{WeekdayNames[todayDow]} · 第{currentWeek}周", 11.5, FontWeight.SemiBold, red, pad, y, w - 2 * pad);
        y += 18;

        if (todayItems.Count == 0)
        {
            DrawText(ctx, "今日无课", 15, FontWeight.SemiBold, ink, pad, y + 18, w - 2 * pad);
            DrawText(ctx, "点击打开课程表", 11.5, FontWeight.Normal, sec, pad, y + 40, w - 2 * pad);
            return;
        }

        var rowH = Math.Min(36, (h - y - pad) / Math.Min(3, todayItems.Count));
        foreach (var item in todayItems.Take(3))
        {
            DrawCourseRow(ctx, item, pad, y, w - 2 * pad, rowH - 4, full, ink, sec);
            y += rowH;
        }
    }

    private void RenderMedium4x2(
        DrawingContext ctx, double w, double h, int todayDow, List<CourseItem> todayItems,
        bool full, Color ink, Color sec, Color sep, Color accentBlue, Color red)
    {
        var pad = Math.Clamp(h * 0.09, 12, 18);
        var leftW = w * 0.36;

        // Left column: Date + Week + Course Count (mirrors CalendarScheduleView Medium)
        DrawText(ctx, WeekdayNames[todayDow], 12.5, FontWeight.SemiBold, red, pad, pad, leftW - pad);
        DrawText(ctx, DateTime.Today.Day.ToString(CultureInfo.InvariantCulture), 34, FontWeight.Light, ink, pad, pad + 16, leftW - pad);
        DrawText(ctx, $"第 {currentWeek} 周", 12, FontWeight.SemiBold, accentBlue, pad, h - pad - 32, leftW - pad);
        DrawText(ctx, todayItems.Count == 0 ? "今日无课" : $"今日 {todayItems.Count} 门课", 11.5, FontWeight.Normal, sec, pad, h - pad - 15, leftW - pad);

        // Hairline divider
        var divX = leftW + 4;
        ctx.DrawLine(new Pen(new SolidColorBrush(sep), 1), new Point(divX, pad), new Point(divX, h - pad));

        // Right column: Today's course list
        var rx = divX + 12;
        var rw = w - rx - pad;
        var y = pad;
        if (todayItems.Count == 0)
        {
            DrawText(ctx, "今日无其他课程", 13.5, FontWeight.Medium, sec, rx, h * 0.42, rw);
            return;
        }

        var maxShow = Math.Min(3, todayItems.Count);
        var rowH = Math.Min(42, (h - 2 * pad) / maxShow);
        foreach (var item in todayItems.Take(maxShow))
        {
            DrawCourseRow(ctx, item, rx, y, rw, rowH - 5, full, ink, sec);
            y += rowH;
        }
    }

    private void RenderLarge4x4(
        DrawingContext ctx, double w, double h, int todayDow, List<CourseItem> todayItems,
        bool full, Color ink, Color sec, Color sep, Color accentBlue, Color red)
    {
        var pad = 16.0;
        var y = pad;

        DrawText(ctx, $"{scheduleName} · 第{currentWeek}周", 13, FontWeight.SemiBold, red, pad, y, w * 0.65);
        DrawText(ctx, $"{DateTime.Today:M月d日} {WeekdayNames[todayDow]}", 12, FontWeight.Medium, sec, w - pad - 96, y + 1, 96, TextAlignment.Right);
        y += 24;

        ctx.DrawLine(new Pen(new SolidColorBrush(sep), 1), new Point(pad, y), new Point(w - pad, y));
        y += 10;

        // Today section
        DrawText(ctx, "今日课程", 11.5, FontWeight.SemiBold, accentBlue, pad, y, w - 2 * pad);
        y += 18;

        if (todayItems.Count == 0)
        {
            DrawText(ctx, "今天没有课程安排", 13, FontWeight.Normal, sec, pad, y + 4, w - 2 * pad);
            y += 32;
        }
        else
        {
            foreach (var item in todayItems.Take(4))
            {
                if (y + 34 > h - pad) break;
                DrawCourseRow(ctx, item, pad, y, w - 2 * pad, 32, full, ink, sec);
                y += 36;
            }
        }

        // Tomorrow section if space remains (rolls into currentWeek + 1 when today is Sunday)
        var tomorrowItems = GetCoursesForDayOffset(todayDow, 1, out var tomorrowDow, out var tomorrowWeek);
        if (y + 52 < h - pad)
        {
            y += 6;
            ctx.DrawLine(new Pen(new SolidColorBrush(sep), 1), new Point(pad, y), new Point(w - pad, y));
            y += 10;
            var isTomorrow = IsNextCalendarDay(todayDow, tomorrowDow, tomorrowWeek);
            var tmrHeader = tomorrowWeek != currentWeek
                ? (isTomorrow ? $"明天 · {WeekdayNames[tomorrowDow]} · 第{tomorrowWeek}周" : $"{WeekdayNames[tomorrowDow]} · 第{tomorrowWeek}周")
                : (isTomorrow ? $"明天 · {WeekdayNames[tomorrowDow]}" : WeekdayNames[tomorrowDow]);
            DrawText(ctx, tmrHeader, 11.5, FontWeight.SemiBold, sec, pad, y, w - 2 * pad);
            y += 18;
            if (tomorrowItems.Count == 0)
            {
                DrawText(ctx, isTomorrow ? "明天无课" : "无课程安排", 12.5, FontWeight.Normal, sec, pad, y, w - 2 * pad);
            }
            else
            {
                foreach (var item in tomorrowItems.Take(3))
                {
                    if (y + 32 > h - pad) break;
                    DrawCourseRow(ctx, item, pad, y, w - 2 * pad, 30, full, ink, sec);
                    y += 34;
                }
            }
        }
    }

    private void RenderExtraLarge4x8(
        DrawingContext ctx, double w, double h, int todayDow, List<CourseItem> todayItems,
        bool full, Color ink, Color sec, Color sep, Color accentBlue, Color red)
    {
        var pad = 16.0;
        var y = pad;

        DrawText(ctx, $"{scheduleName} · 第{currentWeek}周", 14, FontWeight.SemiBold, red, pad, y, w - 2 * pad);
        y += 22;

        for (int offset = 0; offset < 4; offset++)
        {
            if (y + 44 > h - pad) break;
            var list = offset == 0
                ? todayItems
                : GetCoursesForDayOffset(todayDow, offset, out _, out _);
            GetDayInfo(todayDow, offset, out var dayNum, out var dayWeek);
            var weekSuffix = dayWeek != currentWeek ? $" · 第{dayWeek}周" : string.Empty;
            var isTomorrow = offset == 1 && IsNextCalendarDay(todayDow, dayNum, dayWeek);
            var label = offset switch
            {
                0 => $"今天 · {WeekdayNames[dayNum]}",
                _ when isTomorrow => $"明天 · {WeekdayNames[dayNum]}{weekSuffix}",
                _ => $"{WeekdayNames[dayNum]}{weekSuffix}",
            };

            if (offset > 0)
            {
                ctx.DrawLine(new Pen(new SolidColorBrush(sep), 1), new Point(pad, y), new Point(w - pad, y));
                y += 8;
            }
            DrawText(ctx, label, 12, FontWeight.SemiBold, offset == 0 ? accentBlue : sec, pad, y, w - 2 * pad);
            y += 19;

            if (list.Count == 0)
            {
                DrawText(ctx, "无课程安排", 12, FontWeight.Normal, sec, pad + 6, y, w - 2 * pad);
                y += 24;
            }
            else
            {
                foreach (var item in list.Take(4))
                {
                    if (y + 34 > h - pad) break;
                    DrawCourseRow(ctx, item, pad, y, w - 2 * pad, 32, full, ink, sec);
                    y += 36;
                }
            }
            y += 4;
        }
    }

    private static bool IsWeekendDay(int dow1To7) => dow1To7 is 6 or 7;

    private bool IsNextCalendarDay(int todayDow, int targetDow, int targetWeek)
    {
        var zeroBasedToday = todayDow - 1;
        var zeroBasedTarget = (targetWeek - currentWeek) * 7 + (targetDow - 1);
        return zeroBasedTarget - zeroBasedToday == 1;
    }

    /// <summary>
    /// Resolves the logical day step (0 = today, 1+ = following shown days) to a weekday (1=Mon..7=Sun)
    /// and school week. When <see cref="TimetableModel.ShowWeekend"/> is false, steps after today
    /// skip Saturday and Sunday, so step 1 after a Friday is Monday of the next week.
    /// </summary>
    private void GetDayInfo(int todayDow, int dayOffset, out int targetDow, out int targetWeek)
    {
        var zeroBased = todayDow - 1;
        if (model.ShowWeekend || dayOffset <= 0)
        {
            zeroBased += Math.Max(0, dayOffset);
            targetDow = (zeroBased % 7) + 1;
            targetWeek = currentWeek + (zeroBased / 7);
            return;
        }

        var added = 0;
        while (added < dayOffset)
        {
            zeroBased++;
            var dow = (zeroBased % 7) + 1;
            if (IsWeekendDay(dow)) continue;
            added++;
        }
        targetDow = (zeroBased % 7) + 1;
        targetWeek = currentWeek + (zeroBased / 7);
    }

    private List<CourseItem> GetCoursesForDayOffset(int todayDow, int dayOffset, out int targetDow, out int targetWeek)
    {
        GetDayInfo(todayDow, dayOffset, out targetDow, out targetWeek);
        if (!model.ShowWeekend && IsWeekendDay(targetDow)) return [];
        if (targetWeek > totalWeeks) return [];
        var dow = targetDow;
        var wk = targetWeek;
        return allCourses.Where(c => c.Day == dow && WeekMatches(c.WeeksRule, wk)).ToList();
    }

    private void DrawCourseRow(
        DrawingContext ctx, CourseItem item, double x, double y, double width, double height,
        bool full, Color ink, Color sec)
    {
        var darkFull = full && ink.R > 180;
        var barColor = full ? item.Accent : ink;
        var pillBg = full
            ? WidgetHelper.WithAlpha(item.Accent, darkFull ? 0.22 : 0.11)
            : WidgetHelper.WithAlpha(ink, 0.10);

        var rowRect = new Rect(x, y, Math.Max(10, width), Math.Max(22, height));
        ctx.DrawRectangle(new SolidColorBrush(pillBg), null, new RoundedRect(rowRect, 8));

        // macOS signature vertical accent bar
        var barRect = new Rect(x + 4, y + 4, 3.5, Math.Max(12, height - 8));
        ctx.DrawRectangle(new SolidColorBrush(barColor), null, new RoundedRect(barRect, 2));

        var tx = x + 13;
        var tw = Math.Max(20, width - 18);
        DrawText(ctx, item.Name, 12.5, FontWeight.SemiBold, ink, tx, y + 3, tw);

        var subParts = new List<string>();
        if (!string.IsNullOrEmpty(item.StartTime))
            subParts.Add(string.IsNullOrEmpty(item.EndTime) ? item.StartTime : $"{item.StartTime}–{item.EndTime}");
        if (model.ShowRoom && !string.IsNullOrEmpty(item.Room))
            subParts.Add(item.Room);
        if (model.ShowTeacher && !string.IsNullOrEmpty(item.Teacher))
            subParts.Add(item.Teacher);

        if (subParts.Count > 0 && height >= 28)
        {
            DrawText(ctx, string.Join(" · ", subParts), 10.5, FontWeight.Normal, sec, tx, y + 18, tw);
        }
    }

    private static void DrawText(
        DrawingContext ctx, string text, double size, FontWeight weight, Color color,
        double x, double y, double maxWidth, TextAlignment align = TextAlignment.Left)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            new SolidColorBrush(color))
        {
            MaxTextWidth = Math.Max(10, maxWidth),
            MaxTextHeight = size * 1.5,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = align,
        };
        ctx.DrawText(ft, new Point(x, y));
    }

}
