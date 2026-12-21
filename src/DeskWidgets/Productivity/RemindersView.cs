using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed class RemindersView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
        (4, 8),
    ];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private readonly RemindersModel model;
    private IReadOnlyList<ReminderItem> items = [];
    private readonly List<(Rect HitRect, string ItemId)> checkboxHitTargets = [];
    private FileSystemWatcher? watcher;
    private readonly DispatcherTimer pollTimer;
    private bool disposed;

    public RemindersView() : this(new RemindersModel()) { }

    public RemindersView(RemindersModel model)
    {
        this.model = model ?? new RemindersModel();
        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        pollTimer.Tick += (_, _) => ReloadItems();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        PointerPressed += OnPointerPressedHandler;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ReloadItems();
        StartWatcher();
        pollTimer.Start();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        pollTimer.Stop();
        StopWatcher();
    }

    public void Refresh(WidgetLayout layout) => ReloadItems();

    private void ReloadItems()
    {
        items = RemindersStore.Load(model.ShowCompleted);
        InvalidateVisual();
    }

    private void StartWatcher()
    {
        StopWatcher();
        try
        {
            var file = RemindersStore.GetStorePath();
            var dir = Path.GetDirectoryName(file);
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || string.IsNullOrWhiteSpace(name))
                return;

            watcher = new FileSystemWatcher(dir, name)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
        }
        catch
        {
            // Fallback to poll timer.
        }
    }

    private void StopWatcher()
    {
        if (watcher == null) return;
        watcher.Changed -= OnFileChanged;
        watcher.Created -= OnFileChanged;
        watcher.Dispose();
        watcher = null;
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        Dispatcher.UIThread.Post(ReloadItems);
    }

    private void OnPointerPressedHandler(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var pt = e.GetPosition(this);
        foreach (var (hit, id) in checkboxHitTargets)
        {
            if (hit.Contains(pt))
            {
                if (RemindersStore.ToggleCompleted(id))
                {
                    ReloadItems();
                    e.Handled = true;
                }
                return;
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        checkboxHitTargets.Clear();

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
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

        var accentColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorAccentBlue(isDark) : monoFg;
        var inkColor = mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg;
        var mutedColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorSecondaryInk(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.58);
        var circleStrokeColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#636366") : Color.Parse("#C7C7CC"))
            : WidgetHelper.WithAlpha(monoFg, 0.45);
        var dividerColor = mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#38383A") : Color.Parse("#E5E5EA"))
            : WidgetHelper.WithAlpha(monoFg, 0.16);
        var iconGlyphColor = mode == VisualMode.FullColor
            ? Colors.White
            : (monoFg.R + monoFg.G + monoFg.B > 380 ? Color.Parse("#1C1C1E") : Colors.White);

        var accentBrush = new SolidColorBrush(accentColor);
        var inkBrush = new SolidColorBrush(inkColor);
        var mutedBrush = new SolidColorBrush(mutedColor);
        var circlePen = new Pen(new SolidColorBrush(circleStrokeColor), 1.4);
        var dividerPen = new Pen(new SolidColorBrush(dividerColor), 0.8);
        var iconGlyphBrush = new SolidColorBrush(iconGlyphColor);

        var title = string.IsNullOrWhiteSpace(model.ListTitle) ? "提醒事项" : model.ListTitle;
        var countText = items.Count.ToString(CultureInfo.InvariantCulture);

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, title, countText, accentBrush, inkBrush, mutedBrush, circlePen, dividerPen);
                break;

            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, title, countText, accentBrush, inkBrush, mutedBrush, circlePen, dividerPen, iconGlyphBrush);
                break;

            case DiscreteSize.Large4x4:
                RenderLargeOrXL(context, w, h, 7, title, countText, accentBrush, inkBrush, mutedBrush, circlePen, dividerPen, iconGlyphBrush);
                break;

            default:
                RenderLargeOrXL(context, w, h, 16, title, countText, accentBrush, inkBrush, mutedBrush, circlePen, dividerPen, iconGlyphBrush);
                break;
        }
    }

    private void RenderSmall2x2(
        DrawingContext ctx, double w, double h, string title, string countText,
        IBrush accentBrush, IBrush inkBrush, IBrush mutedBrush, IPen circlePen, IPen dividerPen)
    {
        var pad = Math.Clamp(w * 0.085, 13, 18);

        var countFt = MakeText(countText, 19.0, FontWeight.Bold, inkBrush);
        ctx.DrawText(countFt, new Point(w - pad - countFt.Width, pad - 2));

        var titleFt = MakeText(title, 13.0, FontWeight.Bold, accentBrush, Math.Max(40, w - pad * 2 - countFt.Width - 8));
        ctx.DrawText(titleFt, new Point(pad, pad + 2));

        var listTop = pad + 28;
        DrawReminderRows(ctx, pad, listTop, w - pad * 2, h - listTop - pad, 4, 15.5, 12.5, inkBrush, mutedBrush, circlePen, dividerPen, accentBrush);
    }

    private void RenderMedium4x2(
        DrawingContext ctx, double w, double h, string title, string countText,
        IBrush accentBrush, IBrush inkBrush, IBrush mutedBrush, IPen circlePen, IPen dividerPen, IBrush iconGlyphBrush)
    {
        var pad = Math.Clamp(h * 0.09, 14, 20);
        var leftColW = Math.Clamp(w * 0.32, 92, 130);

        // Left top: Apple Reminders blue circular list icon
        var iconR = 16.0;
        DrawListCircleIcon(ctx, new Point(pad + iconR, pad + iconR), iconR, accentBrush, iconGlyphBrush);

        // Left bottom: big bold count stacked above blue title
        var titleFt = new FormattedText(
            title,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            13.0,
            accentBrush)
        {
            MaxTextWidth = leftColW - 8,
            MaxTextHeight = 36.0,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var countFt = MakeText(countText, 24.0, FontWeight.Bold, inkBrush);

        var titleY = h - pad - titleFt.Height;
        ctx.DrawText(titleFt, new Point(pad, titleY));
        ctx.DrawText(countFt, new Point(pad, titleY - countFt.Height - 2));

        // Right column: reminder rows
        var rightLeft = pad + leftColW + 6;
        var rightW = Math.Max(60, w - rightLeft - pad);
        DrawReminderRows(ctx, rightLeft, pad, rightW, h - pad * 2, 4, 16.5, 13.0, inkBrush, mutedBrush, circlePen, dividerPen, accentBrush);
    }

    private void RenderLargeOrXL(
        DrawingContext ctx, double w, double h, int maxRows, string title, string countText,
        IBrush accentBrush, IBrush inkBrush, IBrush mutedBrush, IPen circlePen, IPen dividerPen, IBrush iconGlyphBrush)
    {
        var padX = Math.Clamp(w * 0.055, 16, 22);
        var padY = Math.Clamp(h * 0.042, 14, 22);

        // Top-left: Count stacked above Title
        var countFt = MakeText(countText, 26.0, FontWeight.Bold, inkBrush);
        ctx.DrawText(countFt, new Point(padX, padY - 2));

        var iconR = 16.5;
        var titleFt = MakeText(title, 13.5, FontWeight.Bold, accentBrush, Math.Max(80, w - padX * 2 - iconR * 2 - 12));
        ctx.DrawText(titleFt, new Point(padX, padY + countFt.Height - 1));

        // Top-right: Blue circular list icon
        DrawListCircleIcon(ctx, new Point(w - padX - iconR, padY + iconR + 4), iconR, accentBrush, iconGlyphBrush);

        // Header divider
        var divY = padY + countFt.Height + titleFt.Height + 10;
        ctx.DrawLine(dividerPen, new Point(padX, divY), new Point(w - padX, divY));

        // Rows
        var listTop = divY + 8;
        DrawReminderRows(ctx, padX, listTop, w - padX * 2, h - listTop - padY, maxRows, 17.5, 13.5, inkBrush, mutedBrush, circlePen, dividerPen, accentBrush);
    }

    private void DrawReminderRows(
        DrawingContext ctx, double left, double top, double width, double height,
        int maxRows, double circleDia, double fontSize,
        IBrush inkBrush, IBrush mutedBrush, IPen circlePen, IPen dividerPen, IBrush accentBrush)
    {
        if (items.Count == 0)
        {
            var emptyFt = MakeText("无提醒事项", fontSize, FontWeight.Medium, mutedBrush);
            ctx.DrawText(emptyFt, new Point(left, top + 6));
            return;
        }

        var rowH = Math.Clamp(height / Math.Max(1, Math.Min(maxRows, Math.Max(4, items.Count))), 26, 38);
        var visible = Math.Min(maxRows, Math.Min(items.Count, Math.Max(1, (int)(height / rowH))));

        for (var i = 0; i < visible; i++)
        {
            var item = items[i];
            var rowTop = top + i * rowH;
            var cy = rowTop + rowH * 0.5;
            var r = circleDia * 0.5;
            var center = new Point(left + r + 1, cy);

            if (item.IsCompleted)
            {
                ctx.DrawEllipse(null, new Pen(accentBrush, 1.5), center, r, r);
                ctx.DrawEllipse(accentBrush, null, center, r * 0.62, r * 0.62);
            }
            else
            {
                ctx.DrawEllipse(null, circlePen, center, r, r);
            }

            checkboxHitTargets.Add((new Rect(center.X - r - 6, center.Y - r - 6, circleDia + 12, circleDia + 12), item.Id));

            var textLeft = left + circleDia + 10;
            var ft = MakeText(
                item.Title,
                fontSize,
                FontWeight.Regular,
                item.IsCompleted ? mutedBrush : inkBrush,
                Math.Max(30, width - circleDia - 12));
            ctx.DrawText(ft, new Point(textLeft, cy - ft.Height * 0.5));

            if (i < visible - 1)
            {
                var lineY = rowTop + rowH;
                ctx.DrawLine(dividerPen, new Point(textLeft, lineY), new Point(left + width, lineY));
            }
        }
    }

    private static void DrawListCircleIcon(DrawingContext ctx, Point center, double r, IBrush circleBrush, IBrush glyphBrush)
    {
        ctx.DrawEllipse(circleBrush, null, center, r, r);

        var linePen = new Pen(glyphBrush, Math.Max(1.6, r * 0.115), lineCap: PenLineCap.Round);
        var dotR = Math.Max(1.1, r * 0.08);
        var dy = r * 0.30;
        var dotX = center.X - r * 0.40;
        var lineX1 = center.X - r * 0.18;
        var lineX2 = center.X + r * 0.44;

        for (var k = -1; k <= 1; k++)
        {
            var y = center.Y + k * dy;
            ctx.DrawEllipse(glyphBrush, null, new Point(dotX, y), dotR, dotR);
            ctx.DrawLine(linePen, new Point(lineX1, y), new Point(lineX2, y));
        }
    }

    private static FormattedText MakeText(string text, double size, FontWeight weight, IBrush brush, double maxWidth = double.PositiveInfinity)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            brush);
        if (!double.IsInfinity(maxWidth))
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxTextHeight = size * 1.5;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
        StopWatcher();
    }
}
