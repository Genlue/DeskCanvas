using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas;
using DeskCanvas.Contracts;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskCanvas.Services;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using ClipboardModel = DeskWidgets.Models.ClipboardModel;
using Tools.Models;
using Tools.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Redesigned macOS 27 Golden Gate Clipboard widget:
/// - Clean, crisp native Apple card aesthetic with zero clipping or text overlap across 2×2, 4×2, and 4×4.
/// - Displays recent text, links, hex color swatches, image thumbnails, and file entries with pin indicators.
/// - Clicking an entry copies it immediately with a subtle green confirmation toast.
/// - Clicking the header, "打开" pill, or empty area launches the GlassDesign native Clipboard app.
/// </summary>
public sealed class ClipboardView : FixedWidgetBase<ClipboardModel>, IWidgetActionHandler
{
    public override string? LinkedNativeAppId => "clipboard";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private static readonly Regex HexColorRegex = new(@"^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);

    // Crisp 24×24 vector icons
    private static readonly StreamGeometry ClipboardIconGeo = StreamGeometry.Parse(
        "M 9 3 C 8.45 3 8 3.45 8 4 L 6 4 C 4.9 4 4 4.9 4 6 L 4 19 C 4 20.1 4.9 21 6 21 L 18 21 C 19.1 21 20 20.1 20 19 L 20 6 C 20 4.9 19.1 4 18 4 L 16 4 C 16 3.45 15.55 3 15 3 Z M 9.5 4.8 L 14.5 4.8 C 14.78 4.8 15 5.02 15 5.3 L 15 6.2 C 15 6.48 14.78 6.7 14.5 6.7 L 9.5 6.7 C 9.22 6.7 9 6.48 9 6.2 L 9 5.3 C 9 5.02 9.22 4.8 9.5 4.8 Z M 7.5 10.5 L 16.5 10.5 C 16.9 10.5 17.2 10.8 17.2 11.2 C 17.2 11.6 16.9 11.9 16.5 11.9 L 7.5 11.9 C 7.1 11.9 6.8 11.6 6.8 11.2 C 6.8 10.8 7.1 10.5 7.5 10.5 Z M 7.5 14.5 L 13.5 14.5 C 13.9 14.5 14.2 14.8 14.2 15.2 C 14.2 15.6 13.9 15.9 13.5 15.9 L 7.5 15.9 C 7.1 15.9 6.8 15.6 6.8 15.2 C 6.8 14.8 7.1 14.5 7.5 14.5 Z");

    private static readonly StreamGeometry PinIconGeo = StreamGeometry.Parse(
        "M 16 4 L 14.5 5.5 L 15.5 6.5 L 11.5 10.5 L 8.5 9.5 L 7 11 L 10.2 14.2 L 5 19.4 L 6.4 20.8 L 11.6 15.6 L 14.8 18.8 L 16.3 17.3 L 15.3 14.3 L 19.3 10.3 L 20.3 11.3 L 21.8 9.8 Z");

    private static readonly StreamGeometry ChevronRightGeo = StreamGeometry.Parse(
        "M 9.2 6.2 C 8.8 6.6 8.8 7.2 9.2 7.6 L 13.6 12 L 9.2 16.4 C 8.8 16.8 8.8 17.4 9.2 17.8 C 9.6 18.2 10.2 18.2 10.6 17.8 L 15.7 12.7 C 16.1 12.3 16.1 11.7 15.7 11.3 L 10.6 6.2 C 10.2 5.8 9.6 5.8 9.2 6.2 Z");

    private static readonly StreamGeometry CheckGeo = StreamGeometry.Parse(
        "M 9.5 16.2 L 5.3 12 L 3.9 13.4 L 9.5 19 L 20.5 8 L 19.1 6.6 Z");

    private ClipboardModel model => Model;
    private bool disposed => IsDisposed;
    private bool renderActive => IsRenderActive;
    private readonly ClipboardMonitorService monitor;
    private FileSystemWatcher? fileWatcher;
    private readonly DispatcherTimer toastTimer;
    private string? copiedItemId;

    private Rect headerHit;
    private Rect listViewport;
    private readonly List<(Rect Hit, ClipboardItem Item)> itemHits = [];
    private string? hoveredItemId;
    private bool headerHovered;
    private double scrollOffset;
    private double maxScrollOffset;

    public ClipboardView() : this(new ClipboardModel()) { }

    public ClipboardView(ClipboardModel model) : base(model)
    {
        monitor = ClipboardMonitorService.Instance;
        ClipToBounds = true;

        // Push the initial settings to the shared monitor right away so the history cap and
        // capture toggles are in effect before the first tick/render.
        SyncMonitorSettings();

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            copiedItemId = null;
            InvalidateVisual();
        };

        monitor.HistoryChanged += OnHistoryChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PointerMoved += OnPointerMoved;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;
        PointerWheelChanged += OnPointerWheelChanged;

        SetupHistoryWatcher();
    }

    private void SetupHistoryWatcher()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Const.AppName);
            Directory.CreateDirectory(dir);
            fileWatcher = new FileSystemWatcher(dir, "clipboard_history.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            fileWatcher.Changed += OnExternalHistoryChanged;
            fileWatcher.Created += OnExternalHistoryChanged;
        }
        catch { }
    }

    private readonly object reloadLock = new();
    private DateTime lastExternalReloadUtc = DateTime.MinValue;

    private void OnExternalHistoryChanged(object sender, FileSystemEventArgs e)
    {
        if (disposed) return;
        lock (reloadLock)
        {
            var now = DateTime.UtcNow;
            if ((now - lastExternalReloadUtc).TotalMilliseconds < 350) return;
            lastExternalReloadUtc = now;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            ReloadFromDiskIfChanged();
            InvalidateVisual();
        }, DispatcherPriority.Background);
    }

    private void ReloadFromDiskIfChanged()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Const.AppName,
                "clipboard_history.json");
            if (!File.Exists(path)) return;
            var json = File.ReadAllText(path);
            var diskList = JsonSerializer.Deserialize<List<ClipboardItem>>(json);
            if (diskList == null) return;

            // Only reconcile if count or IDs/pin states diverged (e.g., edited in GlassDesign Clipboard app)
            bool same = diskList.Count == monitor.History.Count;
            if (same)
            {
                for (int i = 0; i < diskList.Count; i++)
                {
                    if (diskList[i].Id != monitor.History[i].Id || diskList[i].IsPinned != monitor.History[i].IsPinned)
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (same) return;

            var existingThumbs = monitor.History
                .Where(x => x.Thumbnail != null)
                .GroupBy(x => x.Id)
                .ToDictionary(g => g.Key, g => g.First().Thumbnail);
            var reusedIds = new HashSet<string>(StringComparer.Ordinal);

            monitor.History.Clear();
            foreach (var item in diskList)
            {
                if (existingThumbs.TryGetValue(item.Id, out var thumb))
                {
                    item.Thumbnail = thumb;
                    reusedIds.Add(item.Id);
                }
                else if (item.Type == ClipboardType.Image && !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath))
                {
                    try
                    {
                        using var fs = File.OpenRead(item.ImagePath);
                        item.Thumbnail = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(fs, 320, Avalonia.Media.Imaging.BitmapInterpolationMode.LowQuality);
                    }
                    catch { }
                }
                monitor.History.Add(item);
            }

            foreach (var (id, thumb) in existingThumbs)
            {
                if (!reusedIds.Contains(id))
                {
                    try { thumb?.Dispose(); } catch { }
                }
            }
        }
        catch { }
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        monitor.AttachView(this, sessionGated: true, initialRenderActive: renderActive);
        InvalidateVisual();
    }

    protected override void OnAttached()
    {
        // Re-apply on attach: the model may have been populated from the stored layout after
        // construction, and another view may have changed the shared monitor in the meantime.
        SyncMonitorSettings();
        InvalidateVisual();
    }

    private void OnUnloaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        monitor.DetachView(this);
    }

    protected override void OnActiveStateChanged(bool isActive)
        => monitor.OnViewRenderActivity(this, IsRenderActive);

    protected override void OnModelUpdated(ClipboardModel previous, ClipboardModel current, WidgetLayout layout)
    {
        scrollOffset = 0;
        SyncMonitorSettings();
        InvalidateVisual();
    }

    /// <summary>
    /// Projects this widget's settings onto the shared clipboard monitor (which still consumes its
    /// own <see cref="Tools.Models.ClipboardModel"/>), so MaxHistoryCount trimming and the
    /// CaptureText/CaptureImages/CaptureFiles toggles take effect immediately.
    /// </summary>
    private void SyncMonitorSettings()
    {
        // Preview/gallery instances are built with a throwaway default model; never let them
        // overwrite the shared monitor settings (e.g. trim a >20-item history down to 20).
        if (IsPreviewMode) return;
        var m = model;
        monitor.UpdateSettings(new Tools.Models.ClipboardModel(
            MaxHistoryCount: Math.Clamp(m.MaxHistoryCount, 5, 100),
            CaptureText: m.CaptureText,
            CaptureImages: m.CaptureImages,
            CaptureFiles: m.CaptureFiles,
            AutoCopyOnClick: m.ClickItemToCopy));
    }

    /// <summary>
    /// Settings-panel actions: "clearHistory" wipes the whole history plus cached images,
    /// "clearCache" only removes cached image files (non-image history is preserved).
    /// </summary>
    public async Task<string?> ExecuteWidgetActionAsync(string action, JsonObject? args)
    {
        switch (action)
        {
            case "clearHistory":
                await Dispatcher.UIThread.InvokeAsync(() => monitor.ClearAll());
                return "ok";

            case "clearCache":
                await Dispatcher.UIThread.InvokeAsync(() => monitor.ClearImageCache());
                return "ok";

            default:
                return null;
        }
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (maxScrollOffset <= 0.5) return;
        double delta = -e.Delta.Y * 42.0;
        double next = Math.Clamp(scrollOffset + delta, 0, maxScrollOffset);
        if (Math.Abs(next - scrollOffset) > 0.25)
        {
            scrollOffset = next;
            e.Handled = true;
            InvalidateVisual();
        }
    }

    private List<ClipboardItem> GetFilteredItems()
    {
        var filter = model.DisplayFilter ?? "All";
        var result = new List<ClipboardItem>(monitor.History.Count);
        foreach (var it in monitor.History)
        {
            bool match = filter switch
            {
                "Pinned" => it.IsPinned,
                "Text" => it.Type == ClipboardType.Text,
                "Images" => it.Type == ClipboardType.Image,
                "Files" => it.Type == ClipboardType.Files,
                _ => true,
            };
            if (match) result.Add(it);
        }
        return result;
    }

    private void OnHistoryChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) InvalidateVisual();
        });
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var pt = e.GetPosition(this);
        bool nextHeader = headerHit.Contains(pt);
        string? nextItem = null;
        if (!nextHeader)
        {
            foreach (var (hit, item) in itemHits)
            {
                if (hit.Contains(pt))
                {
                    nextItem = item.Id;
                    break;
                }
            }
        }

        if (nextHeader != headerHovered || nextItem != hoveredItemId)
        {
            headerHovered = nextHeader;
            hoveredItemId = nextItem;
            Cursor = (nextHeader || nextItem != null) ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        if (headerHovered || hoveredItemId != null)
        {
            headerHovered = false;
            hoveredItemId = null;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pt = e.GetPosition(this);

        if (headerHit.Contains(pt))
        {
            e.Handled = true;
            OpenNativeClipboardApp();
            return;
        }

        foreach (var (hit, item) in itemHits)
        {
            if (hit.Contains(pt))
            {
                e.Handled = true;
                if (model.ClickItemToCopy)
                {
                    if (monitor.CopyToClipboard(item))
                    {
                        copiedItemId = item.Id;
                        toastTimer.Stop();
                        toastTimer.Start();
                        InvalidateVisual();
                    }
                }
                else
                {
                    OpenNativeClipboardApp();
                }
                return;
            }
        }

        // Clicking anywhere else on the widget opens the GlassDesign Clipboard app
        e.Handled = true;
        OpenNativeClipboardApp();
    }

    private static void OpenNativeClipboardApp()
    {
        if (App.Services?.GetService(typeof(IGlassUiShellService)) is IGlassUiShellService glassShell)
        {
            glassShell.TryOpenNativeApp("clipboard");
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        itemHits.Clear();
        headerHit = default;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var cardClip = context.PushClip(new RoundedRect(rect, radius));

        // Background
        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        // Palette
        Color inkPrimary, inkSecondary, inkTertiary, cardFill, cardHover, accent, badgeBg;
        if (mode == VisualMode.Tinted)
        {
            inkPrimary = WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White);
            inkSecondary = WidgetHelper.WithAlpha(inkPrimary, 0.72);
            inkTertiary = WidgetHelper.WithAlpha(inkPrimary, 0.50);
            cardFill = WidgetHelper.WithAlpha(inkPrimary, 0.11);
            cardHover = WidgetHelper.WithAlpha(inkPrimary, 0.20);
            accent = inkPrimary;
            badgeBg = WidgetHelper.WithAlpha(inkPrimary, 0.20);
        }
        else if (mode == VisualMode.ClearDimmed)
        {
            inkPrimary = Colors.White;
            inkSecondary = Color.FromArgb(195, 255, 255, 255);
            inkTertiary = Color.FromArgb(140, 255, 255, 255);
            cardFill = Color.FromArgb(26, 255, 255, 255);
            cardHover = Color.FromArgb(46, 255, 255, 255);
            accent = Colors.White;
            badgeBg = Color.FromArgb(44, 255, 255, 255);
        }
        else
        {
            inkPrimary = WidgetHelper.FullColorPrimaryInk(isDark);
            inkSecondary = WidgetHelper.FullColorSecondaryInk(isDark);
            inkTertiary = WidgetHelper.FullColorTertiaryInk(isDark);
            cardFill = WidgetHelper.FullColorCardSurfaceElevated(isDark);
            cardHover = isDark ? Color.Parse("#3A3A3C") : Color.Parse("#E5E5EA");
            accent = WidgetHelper.FullColorAccentBlue(isDark);
            badgeBg = accent;
        }

        double pad = size == DiscreteSize.Small2x2 ? 13 : 16;
        double headerH = 26;
        headerHit = new Rect(pad, pad, w - pad * 2, headerH);

        // Header: icon badge + "剪贴板" + count pill + open chevron
        double iconBox = 22;
        var iconRect = new Rect(pad, pad + (headerH - iconBox) * 0.5, iconBox, iconBox);
        var iconGeo = WidgetHelper.CreateContinuousSquircle(iconRect, 6.5, 0.6);
        context.DrawGeometry(new SolidColorBrush(badgeBg), null, iconGeo);
        DrawVectorIcon(context, ClipboardIconGeo,
            new Rect(iconRect.X + 4, iconRect.Y + 4, iconBox - 8, iconBox - 8),
            mode == VisualMode.Tinted ? inkPrimary : Colors.White);

        var titleFt = CreateText("剪贴板", 13.5, FontWeight.SemiBold, inkPrimary, w - pad * 2 - 80);
        context.DrawText(titleFt, new Point(iconRect.Right + 8, pad + (headerH - titleFt.Height) * 0.5));

        var items = GetFilteredItems();
        int totalCount = items.Count;
        string rightLabel = totalCount > 0 ? $"{totalCount}" : "打开";
        var openPillBg = headerHovered ? cardHover : cardFill;
        var countFt = CreateText(rightLabel, 11, FontWeight.SemiBold, inkSecondary, 48);
        double pillW = countFt.Width + 24;
        double pillH = 21;
        var openPill = new Rect(w - pad - pillW, pad + (headerH - pillH) * 0.5, pillW, pillH);
        context.DrawGeometry(new SolidColorBrush(openPillBg), null,
            WidgetHelper.CreateContinuousSquircle(openPill, pillH * 0.5, 0.6));
        context.DrawText(countFt, new Point(openPill.X + 8, openPill.Y + (pillH - countFt.Height) * 0.5));
        DrawVectorIcon(context, ChevronRightGeo,
            new Rect(openPill.Right - 15, openPill.Y + (pillH - 12) * 0.5, 12, 12),
            inkSecondary);

        // Content area (scrollable viewport)
        double listTop = pad + headerH + 10;
        double listH = Math.Max(20, h - listTop - pad);
        double listW = w - pad * 2;
        listViewport = new Rect(pad, listTop, listW, listH);

        if (totalCount == 0)
        {
            maxScrollOffset = 0;
            scrollOffset = 0;
            DrawEmptyState(context, listViewport, inkSecondary, inkTertiary, cardFill);
            return;
        }

        int visibleTarget = size switch
        {
            DiscreteSize.Small2x2 => 2,
            DiscreteSize.Medium4x2 => 3,
            _ => 6,
        };
        double gap = size == DiscreteSize.Small2x2 ? 7 : 8;
        double rowH = Math.Clamp((listH - gap * (visibleTarget - 1)) / visibleTarget, 36, 52);
        double stride = rowH + gap;
        double totalContentH = totalCount * rowH + Math.Max(0, totalCount - 1) * gap;
        maxScrollOffset = Math.Max(0, totalContentH - listH);
        scrollOffset = Math.Clamp(scrollOffset, 0, maxScrollOffset);

        bool scrollable = maxScrollOffset > 1.0;
        double rowW = scrollable ? listW - 7 : listW;

        using (context.PushClip(listViewport))
        {
            for (int i = 0; i < totalCount; i++)
            {
                double y = listTop + i * stride - scrollOffset;
                if (y + rowH < listTop - 2) continue;
                if (y > listViewport.Bottom + 2) break;

                var item = items[i];
                var rowRect = new Rect(pad, y, rowW, rowH);
                var hitClipped = rowRect.Intersect(listViewport);
                if (hitClipped.Height > 4)
                    itemHits.Add((hitClipped, item));
                DrawClipRow(context, rowRect, item, size, mode, isDark, inkPrimary, inkSecondary, inkTertiary, cardFill, cardHover, accent);
            }

            // Subtle vertical scroll indicator when history exceeds visible rows
            if (scrollable)
            {
                double trackH = listH - 4;
                double thumbH = Math.Max(18, trackH * (listH / totalContentH));
                double ratio = scrollOffset / maxScrollOffset;
                double thumbY = listTop + 2 + (trackH - thumbH) * ratio;
                var thumbRect = new Rect(pad + listW - 3.2, thumbY, 3.2, thumbH);
                context.DrawGeometry(
                    new SolidColorBrush(WidgetHelper.WithAlpha(inkSecondary, 0.36)),
                    null,
                    WidgetHelper.CreateContinuousSquircle(thumbRect, 1.6, 0.5));
            }
        }
    }

    private void DrawClipRow(
        DrawingContext context, Rect rowRect, ClipboardItem item, DiscreteSize size,
        VisualMode mode, bool isDark,
        Color inkPrimary, Color inkSecondary, Color inkTertiary,
        Color cardFill, Color cardHover, Color accent)
    {
        bool isHovered = hoveredItemId == item.Id;
        bool isCopied = copiedItemId == item.Id;

        double radius = Math.Clamp(rowRect.Height * 0.24, 9, 13);
        var bgColor = isCopied
            ? WidgetHelper.WithAlpha(WidgetHelper.FullColorAccentGreen(isDark), mode == VisualMode.FullColor ? 0.18 : 0.30)
            : (isHovered ? cardHover : cardFill);

        var rowGeo = WidgetHelper.CreateContinuousSquircle(rowRect, radius, 0.6);
        context.DrawGeometry(new SolidColorBrush(bgColor), null, rowGeo);

        double innerPadX = 10;
        double leftX = rowRect.X + innerPadX;
        double rightEdge = rowRect.Right - innerPadX;

        // Leading visual: image thumbnail, color swatch, or crisp type pill
        bool hasLeadingVisual = false;
        double visualSize = Math.Clamp(rowRect.Height - 12, 22, 34);

        if (item.Type == ClipboardType.Image && item.Thumbnail != null)
        {
            var thumbRect = new Rect(leftX, rowRect.Y + (rowRect.Height - visualSize) * 0.5, visualSize, visualSize);
            var clipGeo = WidgetHelper.CreateContinuousSquircle(thumbRect, 6, 0.6);
            using (context.PushGeometryClip(clipGeo))
            {
                context.DrawImage(item.Thumbnail, thumbRect);
            }
            leftX = thumbRect.Right + 9;
            hasLeadingVisual = true;
        }
        else if (item.Type == ClipboardType.Text && TryParseHexColor(item.Text, out var parsedColor))
        {
            var swatchRect = new Rect(leftX, rowRect.Y + (rowRect.Height - visualSize) * 0.5, visualSize, visualSize);
            var swatchGeo = WidgetHelper.CreateContinuousSquircle(swatchRect, visualSize * 0.32, 0.6);
            context.DrawGeometry(new SolidColorBrush(parsedColor),
                new Pen(new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)), 1), swatchGeo);
            leftX = swatchRect.Right + 9;
            hasLeadingVisual = true;
        }

        // Right-side indicator: Copied check / Pin / Timestamp
        if (isCopied)
        {
            var green = WidgetHelper.FullColorAccentGreen(isDark);
            var copiedFt = CreateText("已复制", 11, FontWeight.SemiBold, green, 52);
            context.DrawText(copiedFt, new Point(rightEdge - copiedFt.Width, rowRect.Y + (rowRect.Height - copiedFt.Height) * 0.5));
            rightEdge -= copiedFt.Width + 8;
        }
        else
        {
            if (model.ShowTimestamp && size != DiscreteSize.Small2x2)
            {
                var timeFt = CreateText(item.RelativeTime, 10.5, FontWeight.Medium, inkTertiary, 70);
                context.DrawText(timeFt, new Point(rightEdge - timeFt.Width, rowRect.Y + (rowRect.Height - timeFt.Height) * 0.5));
                rightEdge -= timeFt.Width + 8;
            }
            if (item.IsPinned)
            {
                double pinSize = 12;
                DrawVectorIcon(context, PinIconGeo,
                    new Rect(rightEdge - pinSize, rowRect.Y + (rowRect.Height - pinSize) * 0.5, pinSize, pinSize),
                    WidgetHelper.FullColorAccentOrange(isDark));
                rightEdge -= pinSize + 6;
            }
        }

        // Compact type dot if no leading visual
        if (!hasLeadingVisual)
        {
            Color dotColor = item.Type switch
            {
                ClipboardType.Image => Color.Parse("#BF5AF2"),
                ClipboardType.Files => Color.Parse("#FF9F0A"),
                _ when item.IsLink => accent,
                _ when item.IsCode => Color.Parse("#30D158"),
                _ => inkTertiary,
            };
            context.DrawEllipse(new SolidColorBrush(dotColor), null,
                new Point(leftX + 3.5, rowRect.Y + rowRect.Height * 0.5), 3.5, 3.5);
            leftX += 13;
        }

        double textMaxW = Math.Max(24, rightEdge - leftX);
        string title = SanitizeOneLine(item.DisplayTitle);

        bool showSubtitle = rowRect.Height >= 42 && size != DiscreteSize.Small2x2;
        if (showSubtitle)
        {
            string sub = item.Type switch
            {
                ClipboardType.Image => $"图片 · {item.ImageWidth}×{item.ImageHeight}",
                ClipboardType.Files => item.DisplaySubtitle,
                _ when item.IsLink => "链接",
                _ when item.IsCode => "代码片段",
                _ => item.DisplaySubtitle,
            };
            var tFt = CreateText(title, 12.5, FontWeight.Medium, inkPrimary, textMaxW);
            var sFt = CreateText(SanitizeOneLine(sub), 10.5, FontWeight.Normal, inkSecondary, textMaxW);
            double blockH = tFt.Height + sFt.Height + 1;
            double ty = rowRect.Y + (rowRect.Height - blockH) * 0.5;
            context.DrawText(tFt, new Point(leftX, ty));
            context.DrawText(sFt, new Point(leftX, ty + tFt.Height + 1));
        }
        else
        {
            var tFt = CreateText(title, size == DiscreteSize.Small2x2 ? 12.0 : 12.5, FontWeight.Medium, inkPrimary, textMaxW);
            context.DrawText(tFt, new Point(leftX, rowRect.Y + (rowRect.Height - tFt.Height) * 0.5));
        }
    }

    private static void DrawEmptyState(DrawingContext context, Rect rect, Color inkSecondary, Color inkTertiary, Color cardFill)
    {
        var geo = WidgetHelper.CreateContinuousSquircle(rect, 14, 0.6);
        context.DrawGeometry(new SolidColorBrush(cardFill), null, geo);

        var t1 = CreateText("暂无剪贴板记录", 13, FontWeight.Medium, inkSecondary, rect.Width - 20);
        var t2 = CreateText("复制文字、图片或文件后自动同步", 11, FontWeight.Normal, inkTertiary, rect.Width - 20);
        double totalH = t1.Height + t2.Height + 4;
        double y = rect.Y + (rect.Height - totalH) * 0.5;
        context.DrawText(t1, new Point(rect.X + (rect.Width - t1.Width) * 0.5, y));
        context.DrawText(t2, new Point(rect.X + (rect.Width - t2.Width) * 0.5, y + t1.Height + 4));
    }

    private static bool TryParseHexColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (!HexColorRegex.IsMatch(trimmed)) return false;
        return Color.TryParse(trimmed, out color);
    }

    private static string SanitizeOneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return Regex.Replace(text.Trim(), @"\s+", " ");
    }

    private static void DrawVectorIcon(DrawingContext context, StreamGeometry geo, Rect dest, Color color)
    {
        double scale = Math.Min(dest.Width, dest.Height) / 24.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dest.X, dest.Y)))
        {
            context.DrawGeometry(new SolidColorBrush(color), null, geo);
        }
    }

    private static FormattedText CreateText(string text, double size, FontWeight weight, Color color, double maxWidth) =>
        new(
            text ?? string.Empty,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            new SolidColorBrush(color))
        {
            MaxTextWidth = Math.Max(10, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    protected override void OnDispose()
    {
        toastTimer.Stop();
        monitor.HistoryChanged -= OnHistoryChanged;
        monitor.DetachView(this);
        if (fileWatcher != null)
        {
            fileWatcher.EnableRaisingEvents = false;
            fileWatcher.Dispose();
            fileWatcher = null;
        }
    }
}
