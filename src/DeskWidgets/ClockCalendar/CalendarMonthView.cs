using System.Globalization;
using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

public sealed class CalendarMonthView : FixedWidgetBase<CalendarModel>
{
    public override string? LinkedNativeAppId => "calendar";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private CalendarModel model => Model;

    private static readonly ChineseLunisolarCalendar LunarCal = new();
    private static readonly string[] WeekdayHeaders = ["日", "一", "二", "三", "四", "五", "六"];
    private static readonly string[] MondayFirstWeekdayHeaders = ["一", "二", "三", "四", "五", "六", "日"];
    private static readonly string[] LunarMonthNames =
        ["", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月"];
    private static readonly string[] LunarDayNames =
    [
        "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
    ];

    private DateTime lastDate = DateTime.Today;

    public CalendarMonthView() : this(new CalendarModel(), null) { }

    public CalendarMonthView(CalendarModel model, IWidgetSession? session = null) : base(model, session)
    {
        RegisterTimer(TimeSpan.FromMinutes(1), () =>
        {
            if (DateTime.Today != lastDate)
            {
                lastDate = DateTime.Today;
                InvalidateVisual();
            }
        });
    }

    protected override void OnModelUpdated(CalendarModel previous, CalendarModel current, WidgetLayout layout)
    {
        lastDate = DateTime.Today;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var accentColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorAccentRed(isDark) : monoFg;
        var dayColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var weekendColor = mode == VisualMode.FullColor
            ? Color.Parse("#8E8E93")
            : WidgetHelper.WithAlpha(monoFg, 0.56);
        var sepColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#3A3A3C") : Color.Parse("#D8D8DC"))
            : WidgetHelper.WithAlpha(monoFg, 0.30);
        var todayTextColor = mode == VisualMode.FullColor
            ? Colors.White
            : (monoFg.R + monoFg.G + monoFg.B > 380 ? Color.Parse("#1C1C1E") : Colors.White);

        var accentBrush = new SolidColorBrush(accentColor);
        var dayBrush = new SolidColorBrush(dayColor);
        var weekendBrush = new SolidColorBrush(weekendColor);
        var todayTextBrush = new SolidColorBrush(todayTextColor);

        var mondayFirst = string.Equals(model.FirstDayOfWeek, "Monday", StringComparison.OrdinalIgnoreCase);
        var headers = mondayFirst ? MondayFirstWeekdayHeaders : WeekdayHeaders;

        // "Hollow" today number: the day digit is painted in the card's own background colour
        // (punched out of the accent disc) instead of a contrasting foreground colour.
        var hollowHoleColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorCardBackground(isDark)
            : (monoFg.R + monoFg.G + monoFg.B > 380
                ? Color.FromArgb(0xE6, 0x1C, 0x1C, 0x1E)
                : Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
        // Hairline along the edge of the hole in the colour that contrasts the hole itself, so the
        // punched-out numeral still reads as a hole even when the card surface matches the digit.
        var hollowRimColor = ColorLuminance(hollowHoleColor) > 0.55
            ? Color.FromArgb(0x52, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x61, 0xFF, 0xFF, 0xFF);

        var today = DateTime.Today;
        var scale = Math.Min(w, h) / 180.0;
        var padX = 14.0 * scale;
        var padTop = 14.0 * scale;
        var padBottom = 12.0 * scale;

        // 1. Header: "12月 | 冬月十二"
        var monthFt = new FormattedText(
            $"{today.Month}月",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            Math.Clamp(13.5 * scale, 11, 20),
            accentBrush);
        context.DrawText(monthFt, new Point(padX, padTop));

        if (model.ShowLunar)
        {
            var sepX = padX + monthFt.Width + 6.0 * scale;
            var sepPen = new Pen(new SolidColorBrush(sepColor), Math.Max(1.0, 1.1 * scale));
            context.DrawLine(
                sepPen,
                new Point(sepX, padTop + 2.5 * scale),
                new Point(sepX, padTop + monthFt.Height - 2.5 * scale));

            var lunarStr = FormatLunarDate(today);
            var lunarFt = new FormattedText(
                lunarStr,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                Math.Clamp(12.2 * scale, 10, 18),
                weekendBrush);
            context.DrawText(lunarFt, new Point(sepX + 6.0 * scale, padTop + (monthFt.Height - lunarFt.Height) * 0.5));
        }

        // 2. Weekday header row
        var gridLeft = padX - 2.0 * scale;
        var gridW = w - gridLeft * 2;
        var colW = gridW / 7.0;
        var headerY = padTop + monthFt.Height + 6.0 * scale;
        var headerFontSize = Math.Clamp(10.0 * scale, 8.5, 14.5);

        for (var col = 0; col < 7; col++)
        {
            var isWeekend = mondayFirst ? col >= 5 : (col == 0 || col == 6);
            var wFt = new FormattedText(
                headers[col],
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                headerFontSize,
                isWeekend ? weekendBrush : dayBrush);
            var cx = gridLeft + col * colW + colW * 0.5;
            context.DrawText(wFt, new Point(cx - wFt.Width * 0.5, headerY));
        }

        // 3. Calendar month days grid
        var firstOfMonth = new DateTime(today.Year, today.Month, 1);
        var firstDow = (int)firstOfMonth.DayOfWeek; // Sunday = 0
        var startCol = mondayFirst ? (firstDow + 6) % 7 : firstDow;
        var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var totalCells = startCol + daysInMonth;
        var numRows = (int)Math.Ceiling(totalCells / 7.0);

        var gridTop = headerY + headerFontSize + 7.0 * scale;
        var gridH = Math.Max(40, h - gridTop - padBottom);
        var rowH = gridH / Math.Max(5, numRows);
        var dayFontSize = Math.Clamp(11.4 * scale, 9.5, 16.5);
        var todayRadius = Math.Min(colW, rowH) * 0.44;

        var dayTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var todayTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold);

        for (var day = 1; day <= daysInMonth; day++)
        {
            var cellIdx = startCol + (day - 1);
            var row = cellIdx / 7;
            var col = cellIdx % 7;
            var cx = gridLeft + col * colW + colW * 0.5;
            var cy = gridTop + row * rowH + rowH * 0.5;

            var date = new DateTime(today.Year, today.Month, day);
            var isToday = day == today.Day;
            var dow = (int)date.DayOfWeek;
            var isWeekend = dow == 0 || dow == 6;

            if (isToday && model.HollowTodayNumber)
            {
                DrawHollowTodayMark(
                    context, new Point(cx, cy), todayRadius,
                    day.ToString(CultureInfo.InvariantCulture), todayTypeface, dayFontSize,
                    accentColor, hollowHoleColor, hollowRimColor);
                continue;
            }

            if (isToday)
            {
                context.DrawEllipse(accentBrush, null, new Point(cx, cy), todayRadius, todayRadius);
            }

            var dFt = new FormattedText(
                day.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isToday ? todayTypeface : dayTypeface,
                dayFontSize,
                isToday ? todayTextBrush : (isWeekend ? weekendBrush : dayBrush));
            context.DrawText(dFt, new Point(cx - dFt.Width * 0.5, cy - dFt.Height * 0.5));

            // Exact macOS zh-Hans calendar detail: red underline on lunar 初一 (1st day of lunar month)
            if (model.ShowLunar && !isToday && IsLunarFirstDay(date))
            {
                var lineW = Math.Clamp(13.0 * scale, 10, 20);
                var lineY = cy + dFt.Height * 0.5 + 1.5 * scale;
                var pen = new Pen(accentBrush, Math.Max(1.6, 1.8 * scale), lineCap: PenLineCap.Round);
                context.DrawLine(pen, new Point(cx - lineW * 0.5, lineY), new Point(cx + lineW * 0.5, lineY));
            }
        }
    }

    private static double ColorLuminance(Color c) =>
        (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    /// <summary>
    /// Draws the "today" marker as a filled accent disc with the day number punched out of it:
    /// the digit is painted in the card's background colour (so it reads as a hole) and edged
    /// with a hairline rim in the colour that contrasts the hole.
    /// </summary>
    private static void DrawHollowTodayMark(
        DrawingContext ctx, Point center, double radius, string text,
        Typeface typeface, double fontSize, Color discColor, Color holeColor, Color rimColor)
    {
        ctx.DrawEllipse(new SolidColorBrush(discColor), null, center, radius, radius);

        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            new SolidColorBrush(holeColor));
        var origin = new Point(center.X - ft.Width * 0.5, center.Y - ft.Height * 0.5);
        var glyph = ft.BuildGeometry(origin);
        if (glyph == null) return;

        // Center the glyph's visual bounds on the disc so the punched-out number sits dead-center.
        var bounds = glyph.Bounds;
        var dx = center.X - (bounds.Left + bounds.Right) * 0.5;
        var dy = center.Y - (bounds.Top + bounds.Bottom) * 0.5;
        using (ctx.PushTransform(Matrix.CreateTranslation(dx, dy)))
        {
            ctx.DrawGeometry(new SolidColorBrush(holeColor), null, glyph);
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(rimColor), Math.Max(0.9, radius * 0.10)), glyph);
        }
    }

    private static bool IsLunarFirstDay(DateTime date)
    {
        try
        {
            return LunarCal.GetDayOfMonth(date) == 1;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatLunarDate(DateTime date)
    {
        try
        {
            var y = LunarCal.GetYear(date);
            var m = LunarCal.GetMonth(date);
            var d = LunarCal.GetDayOfMonth(date);
            var leapMonth = LunarCal.GetLeapMonth(y);
            var isLeap = leapMonth > 0 && m == leapMonth;
            if (leapMonth > 0 && m >= leapMonth)
                m--;

            var mName = m >= 1 && m < LunarMonthNames.Length ? LunarMonthNames[m] : $"{m}月";
            var dName = d >= 1 && d < LunarDayNames.Length ? LunarDayNames[d] : $"初{d}";
            return isLeap ? $"闰{mName}{dName}" : $"{mName}{dName}";
        }
        catch
        {
            return string.Empty;
        }
    }

}
