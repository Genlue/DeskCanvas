using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed class StorageView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSuspendable, IWidgetSurfaceHints, IWidgetActivityConsumer, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
    ];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private StorageModel model;
    private readonly IWidgetSession? session;
    private readonly string owner = $"macos-storage-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer pollTimer;

    private IReadOnlyList<DriveEntry> drives;
    private readonly List<(Rect Bounds, string RootPath)> hitTargets = new(8);
    private string? hoveredRootPath;
    private Point? lastDownPos;
    private DateTime lastClickUtc = DateTime.MinValue;
    private string? lastClickedRootPath;

    private bool renderActive;
    private bool isSuspended;
    private bool isAttached;
    private int pollInFlight;
    private bool disposed;

    public StorageView() : this(new StorageModel(), null) { }

    public StorageView(StorageModel model, IWidgetSession? session = null)
    {
        this.model = model ?? new StorageModel();
        this.session = session;
        renderActive = session?.Activity.RenderActive ?? true;
        drives = StorageService.CreatePreviewDrives();

        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        pollTimer.Tick += (_, _) => TriggerPoll();

        Classes.Add("Flush");
        Margin = new Thickness(0);

        AttachedToVisualTree += (_, _) =>
        {
            isAttached = true;
            UpdateTimer();
            TriggerPoll();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            isAttached = false;
            UpdateTimer();
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    public void Refresh(WidgetLayout layout)
    {
        if (layout.Settings is { ValueKind: JsonValueKind.Object } settings)
        {
            try
            {
                var updated = settings.Deserialize<StorageModel>();
                if (updated != null)
                    model = updated;
            }
            catch { }
        }

        InvalidateVisual();
        TriggerPoll();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (session == null) return;
        var wasActive = renderActive;
        renderActive = activity.RenderActive;
        UpdateTimer();
        if (!wasActive && renderActive)
            TriggerPoll();
    }

    public void Suspend()
    {
        isSuspended = true;
        UpdateTimer();
    }

    public void Resume()
    {
        isSuspended = false;
        UpdateTimer();
        TriggerPoll();
    }

    private void UpdateTimer()
    {
        var wanted = isAttached && !isSuspended && renderActive && !disposed;
        if (wanted && !pollTimer.IsEnabled)
            pollTimer.Start();
        else if (!wanted && pollTimer.IsEnabled)
            pollTimer.Stop();
    }

    private void TriggerPoll()
    {
        if (disposed || isSuspended || !renderActive) return;
        if (Interlocked.CompareExchange(ref pollInFlight, 1, 0) != 0) return;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try
        {
            var result = await StorageService
                .QueryDrivesAsync(model, owner, lifetime.Token)
                .ConfigureAwait(false);

            if (disposed) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                drives = result;
                InvalidateVisual();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            Interlocked.Exchange(ref pollInFlight, 0);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!model.DoubleClickToOpen)
        {
            if (hoveredRootPath != null)
            {
                hoveredRootPath = null;
                Cursor = Cursor.Default;
                InvalidateVisual();
            }
            return;
        }

        var pos = e.GetPosition(this);
        string? hit = null;
        for (var i = 0; i < hitTargets.Count; i++)
        {
            if (hitTargets[i].Bounds.Contains(pos))
            {
                hit = hitTargets[i].RootPath;
                break;
            }
        }

        if (!string.Equals(hoveredRootPath, hit, StringComparison.OrdinalIgnoreCase))
        {
            hoveredRootPath = hit;
            Cursor = hit != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hoveredRootPath != null)
        {
            hoveredRootPath = null;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!model.DoubleClickToOpen) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            lastDownPos = e.GetPosition(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!model.DoubleClickToOpen || lastDownPos is null) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - lastDownPos.Value.X;
        var dy = pos.Y - lastDownPos.Value.Y;
        lastDownPos = null;

        if (dx * dx + dy * dy >= 36.0)
        {
            lastClickedRootPath = null;
            return;
        }

        string? hit = null;
        for (var i = 0; i < hitTargets.Count; i++)
        {
            if (hitTargets[i].Bounds.Contains(pos))
            {
                hit = hitTargets[i].RootPath;
                break;
            }
        }

        if (hit == null)
        {
            lastClickedRootPath = null;
            return;
        }

        var now = DateTime.UtcNow;
        if (string.Equals(lastClickedRootPath, hit, StringComparison.OrdinalIgnoreCase) &&
            (now - lastClickUtc).TotalMilliseconds <= 450)
        {
            lastClickedRootPath = null;
            StorageService.TryOpenInExplorer(hit);
            e.Handled = true;
        }
        else
        {
            lastClickedRootPath = hit;
            lastClickUtc = now;
        }
    }

    private static readonly Color[] SegmentPalette =
    [
        Color.Parse("#0A84FF"), // Apple Blue
        Color.Parse("#5E5CE6"), // Apple Indigo
        Color.Parse("#32ADE6"), // Apple Cyan
        Color.Parse("#30D158"), // Apple Green
        Color.Parse("#FF9F0A"), // Apple Orange
        Color.Parse("#BF5AF2"), // Apple Purple
    ];

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        hitTargets.Clear();

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);

        // Match host Widget.Radius pixel-for-pixel (same RoundedRect as SpecularHighlight & LiquidGlassSurface)
        var cardRect = new RoundedRect(new Rect(0, 0, w, h), radius);
        using var cardClip = context.PushClip(cardRect);
        if (mode == VisualMode.FullColor)
        {
            var cardBg = WidgetHelper.FullColorCardBackground(isDark);
            context.DrawRectangle(new SolidColorBrush(cardBg), null, cardRect);
        }

        var fgColor = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => WidgetHelper.FullColorPrimaryInk(isDark),
        };
        IBrush fgBrush = new SolidColorBrush(fgColor);
        var trackColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorTrack(isDark)
            : WidgetHelper.WithAlpha(fgColor, 0.20);

        if (drives.Count == 0)
        {
            RenderEmptyState(context, w, h, fgColor, fgBrush);
            return;
        }

        if (model.DisplayMode == StorageDisplayMode.RingDashboard)
        {
            switch (size)
            {
                case DiscreteSize.Small2x2:
                    if (drives.Count == 1)
                        RenderRingSmallSingle(context, w, h, drives[0], mode, fgColor, fgBrush, trackColor);
                    else
                        RenderRingSmallGrid(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
                case DiscreteSize.Medium4x2:
                    RenderRingMediumRow(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
                default:
                    RenderRingLargeList(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
            }
            return;
        }

        switch (size)
        {
            case DiscreteSize.Small2x2:
                if (drives.Count == 1)
                    RenderBarSmallHero(context, w, h, drives[0], mode, isDark, fgColor, fgBrush, trackColor);
                else
                    RenderBarSmallStack(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
            case DiscreteSize.Medium4x2:
                RenderBarMedium(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
            default:
                RenderBarLarge(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
        }
    }

    private static void RenderEmptyState(DrawingContext ctx, double w, double h, Color fgColor, IBrush fgBrush)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        var iconBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.45));
        DrawDriveGlyph(ctx, DriveKind.LocalDisk, new Point(w * 0.5, h * 0.44), 26, iconBrush);
        var ft = new FormattedText(
            isZh ? "未检测到可用磁盘" : "No Drives Available",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            12.0,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)));
        ctx.DrawText(ft, new Point((w - ft.Width) * 0.5, h * 0.44 + 20));
    }

    private static Color ResolveElevatedFill(VisualMode mode, bool isDark, Color fgColor) =>
        mode == VisualMode.FullColor
            ? WidgetHelper.FullColorCardSurfaceElevated(isDark)
            : WidgetHelper.WithAlpha(fgColor, 0.11);

    private static Color ResolveElevatedRim(VisualMode mode, bool isDark, Color fgColor) =>
        mode == VisualMode.FullColor
            ? WidgetHelper.WithAlpha(fgColor, isDark ? 0.08 : 0.06)
            : WidgetHelper.WithAlpha(fgColor, 0.14);

    private static void DrawElevatedCard(
        DrawingContext ctx, Rect rect, double radius, VisualMode mode, bool isDark, Color fgColor)
    {
        var geo = WidgetHelper.CreateContinuousSquircle(rect, radius);
        ctx.DrawGeometry(
            new SolidColorBrush(ResolveElevatedFill(mode, isDark, fgColor)),
            new Pen(new SolidColorBrush(ResolveElevatedRim(mode, isDark, fgColor)), 0.75),
            geo);
    }

    private static string ShortDriveLetter(DriveEntry d)
    {
        if (string.IsNullOrWhiteSpace(d.DriveLetter)) return "?";
        return d.DriveLetter.TrimEnd(':', '\\', '/');
    }

    private static string CleanVolumeName(DriveEntry d)
    {
        if (!string.IsNullOrWhiteSpace(d.DisplayName))
            return d.DisplayName.Trim();
        return d.DriveLetter;
    }

    private string FormatPrimaryFreeText(DriveEntry d, bool isZh, bool compact = false)
    {
        return model.TextFormat switch
        {
            StorageTextFormat.Percentage => isZh ? $"已用 {d.UsedPercent}%" : $"{d.UsedPercent}% used",
            StorageTextFormat.UsedAndTotal => $"{StorageService.FormatBytes(d.UsedBytes, compact)}/{StorageService.FormatBytes(d.TotalBytes, compact)}",
            _ => isZh
                ? $"{StorageService.FormatBytes(d.FreeBytes, compact)} 可用"
                : $"{StorageService.FormatBytes(d.FreeBytes, compact)} free",
        };
    }

    private void DrawLetterRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        DriveEntry d, Color accent, Color fgColor, Color trackColor, string? centerText = null)
    {
        ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), center, radius, radius);

        var pct = Math.Clamp(d.UsedPercent, 0, 100);
        if (pct >= 100)
        {
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(accent), strokeW), center, radius, radius);
        }
        else if (pct > 0)
        {
            var startRad = -Math.PI / 2.0;
            var sweepRad = (pct / 100.0) * 2.0 * Math.PI;
            var endRad = startRad + sweepRad;
            var startPt = new Point(center.X + Math.Cos(startRad) * radius, center.Y + Math.Sin(startRad) * radius);
            var endPt = new Point(center.X + Math.Cos(endRad) * radius, center.Y + Math.Sin(endRad) * radius);

            var arc = new StreamGeometry();
            using (var gc = arc.Open())
            {
                gc.BeginFigure(startPt, false);
                gc.ArcTo(endPt, new Size(radius, radius), 0, sweepRad > Math.PI, SweepDirection.Clockwise);
                gc.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(accent), strokeW, lineCap: PenLineCap.Round), arc);
        }

        var label = centerText ?? ShortDriveLetter(d);
        var fontSize = label.Length <= 1
            ? Math.Clamp(radius * 0.78, 11.0, 17.0)
            : Math.Clamp(radius * 0.54, 9.5, 13.5);
        var ft = new FormattedText(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            fontSize,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
        ctx.DrawText(ft, new Point(center.X - ft.Width * 0.5, center.Y - ft.Height * 0.5));
    }

    private void RenderBarSmallHero(
        DrawingContext ctx, double w, double h, DriveEntry d,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.085, 13, 16);
        var content = new Rect(pad, pad, w - pad * 2, h - pad * 2);
        RegisterHit(content, d.RootPath, ctx, fgColor, 14);

        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        var accent = ResolveUsageColor(d.UsedPercent, mode, fgColor);

        // Top row: Volume name + subtle drive letter pill
        var letterBadgeFt = new FormattedText(
            d.DriveLetter,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            10.5,
            new SolidColorBrush(mode == VisualMode.FullColor ? accent : WidgetHelper.WithAlpha(fgColor, 0.85)));
        var pillW = letterBadgeFt.Width + 12;
        var pillH = 19.0;
        var pillRect = new Rect(content.Right - pillW, content.Y, pillW, pillH);
        ctx.DrawRectangle(
            new SolidColorBrush(mode == VisualMode.FullColor
                ? WidgetHelper.WithAlpha(accent, 0.16)
                : WidgetHelper.WithAlpha(fgColor, 0.14)),
            null,
            new RoundedRect(pillRect, pillH * 0.5));
        ctx.DrawText(letterBadgeFt, new Point(pillRect.X + (pillW - letterBadgeFt.Width) * 0.5, pillRect.Y + (pillH - letterBadgeFt.Height) * 0.5));

        var nameFt = new FormattedText(
            CleanVolumeName(d),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            13.0,
            fgBrush)
        {
            MaxTextWidth = Math.Max(48, content.Width - pillW - 8),
            MaxTextHeight = 18,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        ctx.DrawText(nameFt, new Point(content.X, content.Y + (pillH - nameFt.Height) * 0.5));

        // Bottom: tactile capacity bar + used/total footer
        var barH = 8.0;
        var footTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);
        var usedFt = new FormattedText(
            isZh ? $"已用 {StorageService.FormatBytes(d.UsedBytes, compact: true)}" : $"Used {StorageService.FormatBytes(d.UsedBytes, compact: true)}",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            footTf,
            10.2,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.56)));
        var totalFt = new FormattedText(
            isZh ? $"共 {StorageService.FormatBytes(d.TotalBytes, compact: true)}" : $"of {StorageService.FormatBytes(d.TotalBytes, compact: true)}",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            footTf,
            10.2,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.56)));

        var footY = content.Bottom - usedFt.Height;
        var barY = footY - barH - 5;
        ctx.DrawText(usedFt, new Point(content.X, footY));
        ctx.DrawText(totalFt, new Point(content.Right - totalFt.Width, footY));
        DrawProgressBar(ctx, new Rect(content.X, barY, content.Width, barH), d, mode, fgColor, trackColor, accent);

        // Middle hero: circular ring + bold free metric
        var midTop = content.Y + pillH + 6;
        var midH = Math.Max(36, barY - midTop - 6);
        var ringR = Math.Clamp(midH * 0.40, 18.0, 26.0);
        var ringCenter = new Point(content.X + ringR + 2, midTop + midH * 0.5);
        DrawLetterRing(ctx, ringCenter, ringR, Math.Clamp(ringR * 0.21, 4.2, 5.8), d, accent, fgColor, trackColor, $"{d.UsedPercent}%");

        var textX = ringCenter.X + ringR + 11;
        var heroVal = model.TextFormat == StorageTextFormat.Percentage
            ? $"{d.UsedPercent}%"
            : StorageService.FormatBytes(d.FreeBytes, compact: true);
        var heroSub = model.TextFormat == StorageTextFormat.Percentage
            ? (isZh ? $"余 {StorageService.FormatBytes(d.FreeBytes, compact: true)}" : $"{StorageService.FormatBytes(d.FreeBytes, compact: true)} free")
            : (isZh ? "可用空间" : "Available");

        var heroFt = new FormattedText(
            heroVal,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            Math.Clamp(content.Width * 0.145, 18.0, 22.0),
            fgBrush)
        {
            MaxTextWidth = Math.Max(40, content.Right - textX),
            MaxTextHeight = 28,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var subFt = new FormattedText(
            heroSub,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            10.8,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)));

        var stackH = heroFt.Height + subFt.Height + 1;
        var stackY = midTop + (midH - stackH) * 0.5;
        ctx.DrawText(heroFt, new Point(textX, stackY));
        ctx.DrawText(subFt, new Point(textX, stackY + heroFt.Height + 1));
    }

    private void RenderBarSmallStack(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.072, 11, 14);
        var content = new Rect(pad, pad, w - pad * 2, h - pad * 2);
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var innerR = Math.Clamp(outerR - pad, 11.0, 15.0);
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

        // 3–4 drives in 2x2: native macOS Batteries-style 2x2 circular ring grid inside elevated squircles
        if (drives.Count >= 3)
        {
            var gap = 7.0;
            var cellW = (content.Width - gap) / 2.0;
            var cellH = (content.Height - gap) / 2.0;
            var ringR = Math.Clamp(Math.Min(cellW, cellH) * 0.28, 15.0, 22.0);
            var strokeW = Math.Clamp(ringR * 0.21, 3.6, 4.8);
            var count = Math.Min(drives.Count, 4);

            for (var i = 0; i < count; i++)
            {
                var col = i % 2;
                var row = i / 2;
                var cell = new Rect(content.X + col * (cellW + gap), content.Y + row * (cellH + gap), cellW, cellH);
                var d = drives[i];
                var accent = ResolveUsageColor(d.UsedPercent, mode, fgColor);

                DrawElevatedCard(ctx, cell, innerR, mode, isDark, fgColor);
                RegisterHit(cell, d.RootPath, ctx, fgColor, innerR);

                var ringCenter = new Point(cell.Center.X, cell.Y + cellH * 0.41);
                DrawLetterRing(ctx, ringCenter, ringR, strokeW, d, accent, fgColor, trackColor);

                var valText = model.TextFormat == StorageTextFormat.Percentage
                    ? $"{d.UsedPercent}%"
                    : StorageService.FormatBytes(d.FreeBytes, compact: true);
                var valFt = new FormattedText(
                    valText,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    10.5,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.86)));
                ctx.DrawText(valFt, new Point(cell.Center.X - valFt.Width * 0.5, ringCenter.Y + ringR + 4));
            }
            return;
        }

        // 2 drives in 2x2: compact header + 2 full-height elevated squircle drive cards (zero dead space)
        var y = content.Y;
        if (model.ShowHeader)
        {
            long totalFree = 0;
            for (var i = 0; i < drives.Count; i++) totalFree += drives[i].FreeBytes;

            var hdrFt = new FormattedText(
                isZh ? "存储空间" : "Storage",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                11.8,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.88)));
            ctx.DrawText(hdrFt, new Point(content.X + 2, y));

            var sumFt = new FormattedText(
                isZh ? $"余 {StorageService.FormatBytes(totalFree, compact: true)}" : $"{StorageService.FormatBytes(totalFree, compact: true)} free",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                10.5,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.54)));
            ctx.DrawText(sumFt, new Point(content.Right - sumFt.Width - 2, y + (hdrFt.Height - sumFt.Height) * 0.5));
            y += hdrFt.Height + 6;
        }

        var remH = Math.Max(40, content.Bottom - y);
        var cardGap = 7.0;
        var cardH = (remH - cardGap) / 2.0;

        var primaryTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var subTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular);
        var pctTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

        for (var i = 0; i < 2 && i < drives.Count; i++)
        {
            var d = drives[i];
            var accent = ResolveUsageColor(d.UsedPercent, mode, fgColor);
            var cardRect = new Rect(content.X, y + i * (cardH + cardGap), content.Width, cardH);

            DrawElevatedCard(ctx, cardRect, innerR, mode, isDark, fgColor);
            RegisterHit(cardRect, d.RootPath, ctx, fgColor, innerR);

            var ringR = Math.Clamp(cardH * 0.30, 15.0, 19.0);
            var strokeW = Math.Clamp(ringR * 0.22, 3.6, 4.6);
            var ringCenter = new Point(cardRect.X + 10 + ringR, cardRect.Center.Y);
            DrawLetterRing(ctx, ringCenter, ringR, strokeW, d, accent, fgColor, trackColor);

            var textX = ringCenter.X + ringR + 10;
            var textRight = cardRect.Right - 10;
            var textW = Math.Max(40, textRight - textX);

            // Row 1: bold available space (or percentage) + right-aligned percentage badge
            var pctFt = new FormattedText(
                $"{d.UsedPercent}%",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                pctTf,
                10.5,
                new SolidColorBrush(mode == VisualMode.FullColor && d.UsedPercent > 80
                    ? accent
                    : WidgetHelper.WithAlpha(fgColor, 0.54)));

            var primaryStr = FormatPrimaryFreeText(d, isZh, compact: true);
            var primaryFt = new FormattedText(
                primaryStr,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                primaryTf,
                12.2,
                fgBrush)
            {
                MaxTextWidth = Math.Max(36, textW - pctFt.Width - 4),
                MaxTextHeight = 17,
                Trimming = TextTrimming.CharacterEllipsis,
            };

            // Row 2: clean volume name + total capacity (no redundant drive letter since ring shows it!)
            var subStr = $"{CleanVolumeName(d)} · {StorageService.FormatBytes(d.TotalBytes, compact: true)}";
            var subFt = new FormattedText(
                subStr,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                subTf,
                10.4,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.58)))
            {
                MaxTextWidth = textW,
                MaxTextHeight = 15,
                Trimming = TextTrimming.CharacterEllipsis,
            };

            var stackH = primaryFt.Height + subFt.Height + 3;
            var topY = cardRect.Center.Y - stackH * 0.5;
            ctx.DrawText(primaryFt, new Point(textX, topY));
            ctx.DrawText(pctFt, new Point(textRight - pctFt.Width, topY + (primaryFt.Height - pctFt.Height) * 0.5));
            ctx.DrawText(subFt, new Point(textX, topY + primaryFt.Height + 3));
        }
    }

    private void RenderBarMedium(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(h * 0.075, 12, 15);
        var content = new Rect(pad, pad, w - pad * 2, h - pad * 2);
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var tileR = Math.Clamp(outerR - pad, 11.0, 15.0);
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

        var y = content.Y;
        if (model.ShowHeader)
        {
            y = DrawHeader(ctx, content, fgColor, 12.5, 10.8);
        }

        var remH = Math.Max(36, content.Bottom - y);
        var count = Math.Clamp(drives.Count, 1, 4);
        var gap = 8.0;
        var cardW = (content.Width - (count - 1) * gap) / count;

        // 1–2 drives: spacious side-by-side macOS cards with circular ring + full volume metrics
        if (count <= 2)
        {
            for (var i = 0; i < count; i++)
            {
                var d = drives[i];
                var accent = ResolveUsageColor(d.UsedPercent, mode, fgColor);
                var cardRect = new Rect(content.X + i * (cardW + gap), y, cardW, remH);
                DrawElevatedCard(ctx, cardRect, tileR, mode, isDark, fgColor);
                RegisterHit(cardRect, d.RootPath, ctx, fgColor, tileR);

                var inner = cardRect.Deflate(new Thickness(12, 10));
                var ringR = Math.Clamp(inner.Height * 0.27, 17.0, 23.0);
                var strokeW = Math.Clamp(ringR * 0.21, 4.0, 5.2);
                var ringCenter = new Point(inner.X + ringR, inner.Y + ringR + 2);
                DrawLetterRing(ctx, ringCenter, ringR, strokeW, d, accent, fgColor, trackColor);

                var textX = ringCenter.X + ringR + 11;
                var textW = Math.Max(40, inner.Right - textX);

                var nameFt = new FormattedText(
                    CleanVolumeName(d),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    12.5,
                    fgBrush)
                {
                    MaxTextWidth = textW,
                    MaxTextHeight = 17,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                var freeFt = new FormattedText(
                    FormatPrimaryFreeText(d, isZh, compact: true),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
                    13.2,
                    new SolidColorBrush(mode == VisualMode.FullColor && d.UsedPercent > 80 ? accent : fgColor))
                {
                    MaxTextWidth = textW,
                    MaxTextHeight = 18,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                var capFt = new FormattedText(
                    isZh
                        ? $"已用 {StorageService.FormatBytes(d.UsedBytes, compact: true)} / {StorageService.FormatBytes(d.TotalBytes, compact: true)}"
                        : $"{StorageService.FormatBytes(d.UsedBytes, compact: true)} / {StorageService.FormatBytes(d.TotalBytes, compact: true)}",
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                    10.2,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.56)))
                {
                    MaxTextWidth = textW,
                    MaxTextHeight = 15,
                    Trimming = TextTrimming.CharacterEllipsis,
                };

                var textStackH = nameFt.Height + freeFt.Height + capFt.Height + 4;
                var textTop = ringCenter.Y - textStackH * 0.5;
                ctx.DrawText(nameFt, new Point(textX, textTop));
                ctx.DrawText(freeFt, new Point(textX, textTop + nameFt.Height + 2));
                ctx.DrawText(capFt, new Point(textX, textTop + nameFt.Height + freeFt.Height + 4));

                // Bottom full-width slim progress bar
                var barH = 6.0;
                DrawProgressBar(ctx, new Rect(inner.X, inner.Bottom - barH, inner.Width, barH), d, mode, fgColor, trackColor, accent);
            }
            return;
        }

        // 3–4 drives: native macOS Batteries-style horizontal row of elevated circular ring tiles
        var tileRingR = Math.Clamp(Math.Min(cardW * 0.30, remH * 0.25), 16.0, 23.0);
        var tileStroke = Math.Clamp(tileRingR * 0.20, 3.8, 5.2);
        for (var i = 0; i < count; i++)
        {
            var d = drives[i];
            var accent = ResolveUsageColor(d.UsedPercent, mode, fgColor);
            var cardRect = new Rect(content.X + i * (cardW + gap), y, cardW, remH);
            DrawElevatedCard(ctx, cardRect, tileR, mode, isDark, fgColor);
            RegisterHit(cardRect, d.RootPath, ctx, fgColor, tileR);

            var ringCenter = new Point(cardRect.Center.X, cardRect.Y + remH * 0.36);
            DrawLetterRing(ctx, ringCenter, tileRingR, tileStroke, d, accent, fgColor, trackColor);

            var valFt = new FormattedText(
                model.TextFormat == StorageTextFormat.Percentage
                    ? $"{d.UsedPercent}%"
                    : StorageService.FormatBytes(d.FreeBytes, compact: true),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                11.8,
                fgBrush);
            var nameFt = new FormattedText(
                CleanVolumeName(d),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                10.0,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.58)))
            {
                MaxTextWidth = Math.Max(30, cardW - 12),
                MaxTextHeight = 14,
                Trimming = TextTrimming.CharacterEllipsis,
            };

            var vy = ringCenter.Y + tileRingR + 6;
            ctx.DrawText(valFt, new Point(cardRect.Center.X - valFt.Width * 0.5, vy));
            ctx.DrawText(nameFt, new Point(cardRect.Center.X - nameFt.Width * 0.5, vy + valFt.Height + 1));
        }
    }

    private void RenderBarLarge(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(w * 0.048, 15, 19);
        var content = new Rect(pad, pad, w - pad * 2, h - pad * 2);
        var y = content.Y;
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

        // macOS System Settings -> Storage Hero Header + Multi-Drive Segmented Bar
        long totalFree = 0;
        long totalCap = 0;
        for (var i = 0; i < drives.Count; i++)
        {
            totalFree += drives[i].FreeBytes;
            totalCap += drives[i].TotalBytes;
        }
        var totalUsedPct = totalCap > 0 ? (int)Math.Round(((totalCap - totalFree) / (double)totalCap) * 100.0) : 0;

        var titleFt = new FormattedText(
            isZh ? "存储空间" : "Storage",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            13.5,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.72)));
        ctx.DrawText(titleFt, new Point(content.X, y));

        var capFt = new FormattedText(
            isZh ? $"总容量 {StorageService.FormatBytes(totalCap)}" : $"Total {StorageService.FormatBytes(totalCap)}",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            11.5,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.54)));
        ctx.DrawText(capFt, new Point(content.Right - capFt.Width, y + (titleFt.Height - capFt.Height) * 0.5));
        y += titleFt.Height + 3;

        // Big bold hero available metric
        var heroValFt = new FormattedText(
            StorageService.FormatBytes(totalFree),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            21.0,
            fgBrush);
        var heroLblFt = new FormattedText(
            isZh ? "可用" : "available",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            12.0,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)));
        var usedPctFt = new FormattedText(
            isZh ? $"已用 {totalUsedPct}%" : $"{totalUsedPct}% used",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            12.0,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62)));

        ctx.DrawText(heroValFt, new Point(content.X, y));
        ctx.DrawText(heroLblFt, new Point(content.X + heroValFt.Width + 6, y + heroValFt.Height - heroLblFt.Height - 2));
        ctx.DrawText(usedPctFt, new Point(content.Right - usedPctFt.Width, y + heroValFt.Height - usedPctFt.Height - 2));
        y += heroValFt.Height + 9;

        // Multi-drive macOS segmented capacity bar
        var segBarH = 11.0;
        var segRect = new Rect(content.X, y, content.Width, segBarH);
        DrawSegmentedStorageBar(ctx, segRect, totalCap, mode, isDark, fgColor, trackColor);
        y += segBarH + 7;

        // Compact legend row for drives
        var legX = content.X;
        var legMax = Math.Min(drives.Count, 4);
        var legH = 14.0;
        for (var i = 0; i < legMax; i++)
        {
            var segColor = mode == VisualMode.FullColor
                ? SegmentPalette[i % SegmentPalette.Length]
                : WidgetHelper.WithAlpha(fgColor, Math.Clamp(0.92 - i * 0.16, 0.32, 0.92));
            var legFt = new FormattedText(
                $"{drives[i].DriveLetter} {StorageService.FormatBytes(drives[i].UsedBytes, compact: true)}",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                10.2,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)));
            if (legX + 10 + legFt.Width > content.Right) break;

            ctx.DrawEllipse(new SolidColorBrush(segColor), null, new Point(legX + 3.5, y + legH * 0.5), 3.2, 3.2);
            ctx.DrawText(legFt, new Point(legX + 10, y + (legH - legFt.Height) * 0.5));
            legX += 10 + legFt.Width + 12;
        }
        y += legH + 10;

        // Grouped Apple Settings continuous-squircle card for individual drives
        var count = Math.Min(drives.Count, 5);
        var groupRect = new Rect(content.X, y, content.Width, Math.Max(48, content.Bottom - y));
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var groupR = Math.Clamp(outerR - pad, 12.0, 16.0);
        DrawElevatedCard(ctx, groupRect, groupR, mode, isDark, fgColor);

        var rowH = groupRect.Height / Math.Max(1, count);
        var divColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorDivider(isDark)
            : WidgetHelper.WithAlpha(fgColor, 0.14);
        var divPen = new Pen(new SolidColorBrush(divColor), 0.75);

        for (var i = 0; i < count; i++)
        {
            var top = groupRect.Y + i * rowH;
            if (i > 0)
            {
                var divY = Math.Floor(top) + 0.5;
                ctx.DrawLine(divPen, new Point(groupRect.X + 52, divY), new Point(groupRect.Right - 12, divY));
            }

            var d = drives[i];
            var rowRect = new Rect(groupRect.X + 12, top + 3, groupRect.Width - 24, rowH - 6);
            RegisterHit(rowRect.Inflate(new Thickness(4, 1)), d.RootPath, ctx, fgColor, 10);

            var accent = (mode == VisualMode.FullColor && d.UsedPercent <= 85)
                ? SegmentPalette[i % SegmentPalette.Length]
                : ResolveUsageColor(d.UsedPercent, mode, fgColor);

            var ringR = Math.Clamp(rowRect.Height * 0.32, 13.0, 16.5);
            var ringCenter = new Point(rowRect.X + ringR, rowRect.Center.Y);
            DrawLetterRing(ctx, ringCenter, ringR, Math.Clamp(ringR * 0.21, 3.2, 4.0), d, accent, fgColor, trackColor);

            // Right side: bold available + subtle percentage
            var rightMainFt = new FormattedText(
                FormatPrimaryFreeText(d, isZh, compact: true),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                12.2,
                fgBrush);
            var rightSubFt = new FormattedText(
                isZh ? $"已用 {d.UsedPercent}%" : $"{d.UsedPercent}% used",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                10.2,
                new SolidColorBrush(mode == VisualMode.FullColor && d.UsedPercent > 80
                    ? accent
                    : WidgetHelper.WithAlpha(fgColor, 0.54)));

            var rightColW = Math.Max(rightMainFt.Width, rightSubFt.Width);
            var rightStackH = rightMainFt.Height + rightSubFt.Height + 1;
            var rightTop = rowRect.Center.Y - rightStackH * 0.5;
            ctx.DrawText(rightMainFt, new Point(rowRect.Right - rightMainFt.Width, rightTop));
            ctx.DrawText(rightSubFt, new Point(rowRect.Right - rightSubFt.Width, rightTop + rightMainFt.Height + 1));

            // Middle: volume name + used / total
            var midX = ringCenter.X + ringR + 11;
            var midW = Math.Max(40, rowRect.Right - rightColW - 10 - midX);
            var nameFt = new FormattedText(
                CleanVolumeName(d),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                12.8,
                fgBrush)
            {
                MaxTextWidth = midW,
                MaxTextHeight = 18,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            var subFt = new FormattedText(
                isZh
                    ? $"已用 {StorageService.FormatBytes(d.UsedBytes, compact: true)} / 共 {StorageService.FormatBytes(d.TotalBytes, compact: true)}"
                    : $"{StorageService.FormatBytes(d.UsedBytes, compact: true)} of {StorageService.FormatBytes(d.TotalBytes, compact: true)}",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                10.4,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.58)))
            {
                MaxTextWidth = midW,
                MaxTextHeight = 15,
                Trimming = TextTrimming.CharacterEllipsis,
            };

            var midStackH = nameFt.Height + subFt.Height + 2;
            var midTop = rowRect.Center.Y - midStackH * 0.5;
            ctx.DrawText(nameFt, new Point(midX, midTop));
            ctx.DrawText(subFt, new Point(midX, midTop + nameFt.Height + 2));
        }
    }

    private void DrawSegmentedStorageBar(
        DrawingContext ctx, Rect rect, long totalCap,
        VisualMode mode, bool isDark, Color fgColor, Color trackColor)
    {
        var r = rect.Height * 0.5;
        ctx.DrawRectangle(new SolidColorBrush(trackColor), null, new RoundedRect(rect, r));
        if (totalCap <= 0) return;

        using (ctx.PushClip(new RoundedRect(rect, r)))
        {
            var x = rect.X;
            var gap = 2.0;
            for (var i = 0; i < drives.Count; i++)
            {
                var used = Math.Max(0L, drives[i].TotalBytes - drives[i].FreeBytes);
                var segW = rect.Width * (used / (double)totalCap);
                if (segW < 3.0) continue;

                var segColor = mode == VisualMode.FullColor
                    ? SegmentPalette[i % SegmentPalette.Length]
                    : WidgetHelper.WithAlpha(fgColor, Math.Clamp(0.92 - i * 0.16, 0.32, 0.92));
                var drawW = Math.Max(2.0, segW - gap);
                ctx.DrawRectangle(new SolidColorBrush(segColor), null, new Rect(x, rect.Y, drawW, rect.Height));
                x += segW;
                if (x >= rect.Right) break;
            }
        }
    }

    private double DrawHeader(DrawingContext ctx, Rect content, Color fgColor, double titleSize, double sumSize)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        var hdrFt = new FormattedText(
            isZh ? "存储空间" : "Storage",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            titleSize,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
        ctx.DrawText(hdrFt, new Point(content.X + 2, content.Y));

        long totalFree = 0;
        long totalCap = 0;
        for (var i = 0; i < drives.Count; i++)
        {
            totalFree += drives[i].FreeBytes;
            totalCap += drives[i].TotalBytes;
        }

        var sumStr = isZh
            ? $"{StorageService.FormatBytes(totalFree, compact: true)} 可用 / 共 {StorageService.FormatBytes(totalCap, compact: true)}"
            : $"{StorageService.FormatBytes(totalFree, compact: true)} free of {StorageService.FormatBytes(totalCap, compact: true)}";
        var sumFt = new FormattedText(
            sumStr,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            sumSize,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.56)));
        ctx.DrawText(sumFt, new Point(content.Right - sumFt.Width - 2, content.Y + (hdrFt.Height - sumFt.Height) * 0.5));

        return content.Y + hdrFt.Height + 7;
    }

    private void DrawProgressBar(
        DrawingContext ctx, Rect rect, DriveEntry d,
        VisualMode mode, Color fgColor, Color trackColor, Color? accentOverride = null)
    {
        var r = rect.Height * 0.5;
        ctx.DrawRectangle(new SolidColorBrush(trackColor), null, new RoundedRect(rect, r));
        if (d.UsedFraction > 0.004)
        {
            var fillW = Math.Clamp(rect.Width * d.UsedFraction, rect.Height, rect.Width);
            var fillColor = accentOverride ?? ResolveUsageColor(d.UsedPercent, mode, fgColor);
            ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new RoundedRect(new Rect(rect.X, rect.Y, fillW, rect.Height), r));
        }
    }

    private void RenderRingSmallSingle(
        DrawingContext ctx, double w, double h, DriveEntry d,
        VisualMode mode, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.085, 13, 18);
        RegisterHit(new Rect(pad, pad, w - pad * 2, h - pad * 2), d.RootPath, ctx, fgColor, 12);

        var ringRadius = Math.Min(w, h) * 0.195;
        var ringCenter = new Point(pad + ringRadius, pad + ringRadius);
        var strokeW = Math.Clamp(ringRadius * 0.18, 5.0, 8.0);
        DrawDriveRing(ctx, ringCenter, ringRadius, strokeW, d, mode, fgColor, trackColor);

        var pctSize = Math.Clamp(Math.Min(w, h) * 0.21, 24, 36);
        var bigText = model.TextFormat == StorageTextFormat.FreeSpace
            ? StorageService.FormatBytes(d.FreeBytes, compact: true)
            : $"{d.UsedPercent}%";
        var bigFt = new FormattedText(
            bigText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            pctSize,
            new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
        ctx.DrawText(bigFt, new Point(pad - 1, h - pad - bigFt.Height + 2));
    }

    private void RenderRingSmallGrid(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.075, 11, 14);
        var gap = 7.0;
        var cellW = (w - pad * 2 - gap) / 2.0;
        var cellH = (h - pad * 2 - gap) / 2.0;
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var tileR = Math.Clamp(outerR - pad, 10.0, 14.0);
        var ringRadius = Math.Clamp(Math.Min(cellW, cellH) * 0.30, 15.0, 22.0);
        var strokeW = Math.Clamp(ringRadius * 0.20, 3.8, 5.2);

        for (var i = 0; i < 4; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var cell = new Rect(pad + col * (cellW + gap), pad + row * (cellH + gap), cellW, cellH);
            var d = i < drives.Count ? drives[i] : null;
            if (d != null)
            {
                DrawElevatedCard(ctx, cell, tileR, mode, isDark, fgColor);
                RegisterHit(cell, d.RootPath, ctx, fgColor, tileR);
            }
            var ringCenter = new Point(cell.Center.X, cell.Y + cellH * 0.42);
            if (d != null)
            {
                DrawLetterRing(ctx, ringCenter, ringRadius, strokeW, d, ResolveUsageColor(d.UsedPercent, mode, fgColor), fgColor, trackColor);
                var lbl = new FormattedText(
                    model.TextFormat == StorageTextFormat.Percentage
                        ? $"{d.UsedPercent}%"
                        : StorageService.FormatBytes(d.FreeBytes, compact: true),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    10.2,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.84)));
                ctx.DrawText(lbl, new Point(cell.Center.X - lbl.Width * 0.5, ringCenter.Y + ringRadius + 4));
            }
            else
            {
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), ringCenter, ringRadius, ringRadius);
            }
        }
    }

    private void RenderRingMediumRow(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(h * 0.08, 12, 16);
        var gap = 8.0;
        var slotCount = Math.Clamp(drives.Count, 2, 4);
        var cardW = (w - pad * 2 - (slotCount - 1) * gap) / slotCount;
        var cardH = h - pad * 2;
        var outerR = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var tileR = Math.Clamp(outerR - pad, 11.0, 15.0);
        var ringRadius = Math.Clamp(Math.Min(cardW * 0.30, cardH * 0.27), 18.0, 26.0);
        var strokeW = Math.Clamp(ringRadius * 0.19, 4.2, 5.8);

        var titleTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var subTf = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular);

        for (var i = 0; i < slotCount; i++)
        {
            var cardRect = new Rect(pad + i * (cardW + gap), pad, cardW, cardH);
            var d = i < drives.Count ? drives[i] : null;
            if (d != null)
            {
                DrawElevatedCard(ctx, cardRect, tileR, mode, isDark, fgColor);
                RegisterHit(cardRect, d.RootPath, ctx, fgColor, tileR);
            }

            var ringCenter = new Point(cardRect.Center.X, cardRect.Y + cardH * 0.38);
            if (d != null)
            {
                DrawLetterRing(ctx, ringCenter, ringRadius, strokeW, d, ResolveUsageColor(d.UsedPercent, mode, fgColor), fgColor, trackColor);

                var primary = new FormattedText(
                    model.TextFormat == StorageTextFormat.Percentage
                        ? $"{d.UsedPercent}%"
                        : StorageService.FormatBytes(d.FreeBytes, compact: true),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    titleTf,
                    12.5,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
                var py = ringCenter.Y + ringRadius + 7;
                ctx.DrawText(primary, new Point(cardRect.Center.X - primary.Width * 0.5, py));

                var sub = new FormattedText(
                    CleanVolumeName(d),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    subTf,
                    10.2,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.60)))
                {
                    MaxTextWidth = Math.Max(36, cardW - 14),
                    MaxTextHeight = 14,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                ctx.DrawText(sub, new Point(cardRect.Center.X - sub.Width * 0.5, py + primary.Height + 1));
            }
            else
            {
                ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), ringCenter, ringRadius, ringRadius);
            }
        }
    }

    private void RenderRingLargeList(
        DrawingContext ctx, double w, double h,
        VisualMode mode, bool isDark, Color fgColor, IBrush fgBrush, Color trackColor)
    {
        RenderBarLarge(ctx, w, h, mode, isDark, fgColor, fgBrush, trackColor);
    }

    private void DrawDriveRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        DriveEntry? d, VisualMode mode, Color fgColor, Color trackColor)
    {
        ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), strokeW), center, radius, radius);
        if (d == null) return;

        var ringColor = ResolveUsageColor(d.UsedPercent, mode, fgColor);
        var pct = Math.Clamp(d.UsedPercent, 0, 100);
        if (pct >= 100)
        {
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(ringColor), strokeW), center, radius, radius);
        }
        else if (pct > 0)
        {
            var startRad = -Math.PI / 2.0;
            var sweepRad = (pct / 100.0) * 2.0 * Math.PI;
            var endRad = startRad + sweepRad;
            var startPt = new Point(center.X + Math.Cos(startRad) * radius, center.Y + Math.Sin(startRad) * radius);
            var endPt = new Point(center.X + Math.Cos(endRad) * radius, center.Y + Math.Sin(endRad) * radius);

            var arc = new StreamGeometry();
            using (var gc = arc.Open())
            {
                gc.BeginFigure(startPt, false);
                gc.ArcTo(endPt, new Size(radius, radius), 0, sweepRad > Math.PI, SweepDirection.Clockwise);
                gc.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(ringColor), strokeW, lineCap: PenLineCap.Round), arc);
        }

        DrawDriveGlyph(ctx, d.Kind, center, radius * 0.88, new SolidColorBrush(fgColor));
    }

    private void RegisterHit(Rect rect, string rootPath, DrawingContext ctx, Color fgColor, double radius)
    {
        hitTargets.Add((rect, rootPath));
        if (model.DoubleClickToOpen && string.Equals(hoveredRootPath, rootPath, StringComparison.OrdinalIgnoreCase))
        {
            var geo = WidgetHelper.CreateContinuousSquircle(rect, radius);
            ctx.DrawGeometry(
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.08)),
                null,
                geo);
        }
    }

    private Color ResolveUsageColor(int percent, VisualMode mode, Color monoFg)
    {
        if (mode != VisualMode.FullColor)
            return monoFg;

        if (!model.UseWarningColors)
            return Color.Parse("#0A84FF");

        if (percent > 90) return Color.Parse("#FF453A");
        if (percent > 80) return Color.Parse("#FF9F0A");
        return Color.Parse("#0A84FF");
    }

    private static void DrawDriveGlyph(DrawingContext ctx, DriveKind kind, Point c, double size, IBrush brush)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var s = size;

        switch (kind)
        {
            case DriveKind.Removable:
            {
                var head = new Rect(c.X - 0.18 * s, c.Y - 0.38 * s, 0.36 * s, 0.22 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(head, 0.04 * s));
                var body = new Rect(c.X - 0.26 * s, c.Y - 0.16 * s, 0.52 * s, 0.54 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.12 * s));
                var dotR = Math.Max(0.9, 0.045 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X, c.Y + 0.22 * s), dotR, dotR);
                break;
            }
            case DriveKind.Network:
            {
                var box = new Rect(c.X - 0.32 * s, c.Y - 0.36 * s, 0.64 * s, 0.40 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(box, 0.10 * s));
                var dotR = Math.Max(0.85, 0.04 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X + 0.16 * s, c.Y - 0.16 * s), dotR, dotR);
                ctx.DrawLine(pen, new Point(c.X, c.Y + 0.04 * s), new Point(c.X, c.Y + 0.24 * s));
                ctx.DrawLine(pen, new Point(c.X - 0.34 * s, c.Y + 0.28 * s), new Point(c.X - 0.09 * s, c.Y + 0.28 * s));
                ctx.DrawLine(pen, new Point(c.X + 0.09 * s, c.Y + 0.28 * s), new Point(c.X + 0.34 * s, c.Y + 0.28 * s));
                ctx.DrawEllipse(null, pen, new Point(c.X, c.Y + 0.28 * s), 0.075 * s, 0.075 * s);
                break;
            }
            default:
            {
                var body = new Rect(c.X - 0.40 * s, c.Y - 0.27 * s, 0.80 * s, 0.54 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.10 * s));
                ctx.DrawLine(pen, new Point(c.X - 0.40 * s, c.Y + 0.04 * s), new Point(c.X + 0.40 * s, c.Y + 0.04 * s));
                var dotR = Math.Max(0.95, 0.04 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X + 0.22 * s, c.Y + 0.155 * s), dotR, dotR);
                if (kind == DriveKind.System)
                    ctx.DrawLine(pen, new Point(c.X - 0.24 * s, c.Y + 0.155 * s), new Point(c.X - 0.04 * s, c.Y + 0.155 * s));
                break;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
