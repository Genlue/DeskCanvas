using System.Globalization;
using Avalonia;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Today Date 2×2 widget ("日历 · 今日日期"):
/// Top centered "周日 12月", bottom huge day number side-by-side with stacked lunar date.
/// </summary>
public sealed class CalendarDayView : FixedWidgetBase<CalendarModel>
{
    public override string? LinkedNativeAppId => "calendar";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private CalendarModel model => Model;

    private DateTime lastDate = DateTime.Today;

    public CalendarDayView() : this(new CalendarModel(), null) { }

    public CalendarDayView(CalendarModel model, IWidgetSession? session = null) : base(model, session)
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

    protected override void OnAttached()
    {
        lastDate = DateTime.Today;
        InvalidateVisual();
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

        var weekdayColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorAccentRed(isDark) : monoFg;
        var monthColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorSecondaryInk(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.65);
        var inkColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;

        var today = DateTime.Today;
        var side = Math.Min(w, h);
        var culture = CultureInfo.CurrentUICulture;
        var boldFace = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold);
        var dayFace = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);
        var lunarFace = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

        // 1. Top centered header: "周日 12月"
        var headerSize = Math.Clamp(side * 0.132, 11, 24);
        var headerGap = side * 0.042;
        var headerY = h * 0.145;

        var ftWeekday = new FormattedText(ChineseLunarHelper.FormatShortWeekday(today), culture, FlowDirection.LeftToRight, boldFace, headerSize, new SolidColorBrush(weekdayColor));
        var ftMonth = new FormattedText($"{today.Month}月", culture, FlowDirection.LeftToRight, boldFace, headerSize, new SolidColorBrush(monthColor));

        var totalHeaderW = ftWeekday.Width + headerGap + ftMonth.Width;
        var startX = (w - totalHeaderW) * 0.5;
        context.DrawText(ftWeekday, new Point(startX, headerY));
        context.DrawText(ftMonth, new Point(startX + ftWeekday.Width + headerGap, headerY));

        // 2. Bottom: Giant "20" + vertical stacked lunar date ("冬/月/十/二")
        var headerBottom = headerY + Math.Max(ftWeekday.Height, ftMonth.Height);
        var availH = Math.Max(20, h - headerBottom - h * 0.08);
        var availW = Math.Max(20, w - w * 0.14);

        var dayText = today.Day.ToString(CultureInfo.InvariantCulture);
        var lunarStr = model.ShowLunar ? ChineseLunarHelper.FormatLunarMonthDay(today) : string.Empty;
        var lunarChars = ExtractChars(lunarStr);

        var dayFontSize = Math.Clamp(side * 0.505, 28, 96);
        var lunarFontSize = Math.Clamp(side * 0.095, 9, 18);
        var lunarGap = lunarChars.Length > 0 ? side * 0.025 : 0.0;

        var ftDay = new FormattedText(dayText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, dayFace, dayFontSize, new SolidColorBrush(inkColor));
        var maxLunarW = lunarChars.Length > 0 ? lunarFontSize * 1.05 : 0.0;
        var totalBottomW = ftDay.Width + lunarGap + maxLunarW;

        if (totalBottomW > availW && totalBottomW > 0)
        {
            var scale = availW / totalBottomW;
            dayFontSize *= scale;
            lunarFontSize *= scale;
            lunarGap *= scale;
            ftDay = new FormattedText(dayText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, dayFace, dayFontSize, new SolidColorBrush(inkColor));
            maxLunarW = lunarChars.Length > 0 ? lunarFontSize * 1.05 : 0.0;
            totalBottomW = ftDay.Width + lunarGap + maxLunarW;
        }

        var dayCapH = dayFontSize * 0.72;
        var dayInkOffset = Math.Max(0, ftDay.Baseline - dayCapH);
        var bottomCenterY = headerBottom + availH * 0.48;
        var dayInkTopY = bottomCenterY - dayCapH * 0.5;
        var groupStartX = (w - totalBottomW) * 0.5;

        context.DrawText(ftDay, new Point(groupStartX, dayInkTopY - dayInkOffset));

        if (lunarChars.Length > 0)
        {
            var lunarBrush = new SolidColorBrush(inkColor);
            var colX = groupStartX + ftDay.Width + lunarGap;
            var stackH = Math.Min(dayCapH * 0.86, lunarFontSize * lunarChars.Length * 1.12);
            var step = stackH / lunarChars.Length;
            var effSize = Math.Min(lunarFontSize, Math.Max(8, step * 0.92));
            var stackTopY = dayInkTopY + (dayCapH - stackH) * 0.5;

            for (var i = 0; i < lunarChars.Length; i++)
            {
                var ftCh = new FormattedText(lunarChars[i], culture, FlowDirection.LeftToRight, lunarFace, effSize, lunarBrush);
                var cx = colX + (maxLunarW - ftCh.Width) * 0.5;
                var cy = stackTopY + (i + 0.5) * step - ftCh.Height * 0.5;
                context.DrawText(ftCh, new Point(cx, cy));
            }
        }
    }

    private static string[] ExtractChars(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<string>(text.Length);
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            var s = e.GetTextElement();
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
        }
        return [.. list];
    }

}
