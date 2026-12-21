using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskCanvas.Services;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

public sealed class MultiDashboardView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSuspendable, IWidgetSurfaceHints, IWidgetActivityConsumer, IDisposable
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
    public bool UsesGlassFrameInColorful => true;

    private MultiDashboardModel model;
    private readonly IWidgetSession? session;
    private readonly string owner = $"macos-multidashboard-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource lifetime = new();
    private readonly Action tickAction;

    private readonly double[] percents = new double[4];
    private bool renderActive;
    private bool isSuspended;
    private bool isAttached;
    private int tickSubscribed;
    private int pollInFlight;
    private bool disposed;

    public MultiDashboardView() : this(new MultiDashboardModel(), null) { }

    public MultiDashboardView(MultiDashboardModel model, IWidgetSession? session = null)
    {
        this.model = model ?? new MultiDashboardModel();
        this.session = session;
        renderActive = session?.Activity.RenderActive ?? true;

        SeedPreviewValues();
        tickAction = TriggerPoll;

        Classes.Add("Flush");
        Margin = new Thickness(0);

        AttachedToVisualTree += (_, _) =>
        {
            isAttached = true;
            UpdateSubscription();
            TriggerPoll();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            isAttached = false;
            UpdateSubscription();
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    private void SeedPreviewValues()
    {
        for (var i = 0; i < 4; i++)
            percents[i] = MultiDashboardModel.GetPreviewPercent(model.GetSlot(i));
    }

    public void Refresh(WidgetLayout layout)
    {
        if (layout.Settings is { ValueKind: JsonValueKind.Object } settings)
        {
            try
            {
                var updated = settings.Deserialize<MultiDashboardModel>();
                if (updated != null)
                    model = updated;
            }
            catch { }
        }

        SeedPreviewValues();
        InvalidateVisual();
        TriggerPoll();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (session == null) return;
        var wasActive = renderActive;
        renderActive = activity.RenderActive;
        UpdateSubscription();
        if (!wasActive && renderActive)
            TriggerPoll();
    }

    public void Suspend()
    {
        isSuspended = true;
        UpdateSubscription();
    }

    public void Resume()
    {
        isSuspended = false;
        UpdateSubscription();
        TriggerPoll();
    }

    private void UpdateSubscription()
    {
        var wanted = isAttached && !isSuspended && renderActive && !disposed;
        if (wanted && Interlocked.CompareExchange(ref tickSubscribed, 1, 0) == 0)
        {
            TimerService.Timer1Second.Subscribe(tickAction);
        }
        else if (!wanted && Interlocked.CompareExchange(ref tickSubscribed, 0, 1) == 1)
        {
            TimerService.Timer1Second.Unsubscribe(tickAction);
        }
    }

    private void TriggerPoll()
    {
        if (disposed || isSuspended || !renderActive || WidgetPreviewExporter.IsExporting) return;
        if (Interlocked.CompareExchange(ref pollInFlight, 1, 0) != 0) return;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try
        {
            var slots = new[] { model.GetSlot(0), model.GetSlot(1), model.GetSlot(2), model.GetSlot(3) };
            var cache = new Dictionary<MetricType, double>(4);
            var nextValues = new double[4];

            for (var i = 0; i < 4; i++)
            {
                if (disposed || lifetime.IsCancellationRequested) return;
                var type = slots[i];
                if (!cache.TryGetValue(type, out var pct))
                {
                    var sysMetric = MultiDashboardModel.ToSystemMetric(type);
                    using var lease = await SharedDataServices.SystemMetrics
                        .AcquireAsync(owner, sysMetric, lifetime.Token)
                        .ConfigureAwait(false);
                    var ratio = lease.Snapshot.Value?.Ratio;
                    pct = ratio.HasValue ? Math.Clamp(ratio.Value * 100.0, 0.0, 100.0) : percents[i];
                    cache[type] = pct;
                }
                nextValues[i] = pct;
            }

            if (disposed) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                for (var i = 0; i < 4; i++)
                    percents[i] = nextValues[i];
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

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);

        var fgColor = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => Colors.White,
        };
        var fgBrush = new SolidColorBrush(fgColor);
        var trackColor = WidgetHelper.WithAlpha(fgColor, 0.20);

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmallGrid2x2(context, w, h, mode, fgColor, trackColor);
                break;

            case DiscreteSize.Medium4x2:
                RenderMediumRow4(context, w, h, mode, fgColor, trackColor);
                break;

            default:
                RenderLargeList(context, w, h, mode, fgColor, fgBrush, trackColor);
                break;
        }
    }

    private void RenderSmallGrid2x2(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.08, 12, 16);
        var cellW = (w - pad * 2) / 2.0;
        var cellH = (h - pad * 2) / 2.0;
        var ringRadius = Math.Min(cellW, cellH) * 0.39;
        var strokeW = Math.Clamp(ringRadius * 0.18, 4.2, 6.5);

        for (var i = 0; i < 4; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var cx = pad + col * cellW + cellW * 0.5;
            var cy = pad + row * cellH + cellH * 0.5;
            var metric = model.GetSlot(i);
            var pct = (int)Math.Round(Math.Clamp(percents[i], 0, 100));
            DrawMetricRing(ctx, new Point(cx, cy), ringRadius, strokeW, metric, pct, mode, fgColor, trackColor);
        }
    }

    private void RenderMediumRow4(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, Color trackColor)
    {
        var padX = Math.Clamp(w * 0.055, 16, 24);
        var colW = (w - padX * 2) / 4.0;
        var ringRadius = Math.Min(colW * 0.38, h * 0.235);
        var strokeW = Math.Clamp(ringRadius * 0.18, 4.5, 6.8);
        var ringY = model.ShowMetricLabelInMedium ? h * 0.37 : h * 0.41;

        var pctFontSize = Math.Clamp(h * 0.11, 13, 17);
        var pctTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);
        var labelTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular);

        for (var i = 0; i < 4; i++)
        {
            var cx = padX + colW * i + colW * 0.5;
            var metric = model.GetSlot(i);
            var pct = (int)Math.Round(Math.Clamp(percents[i], 0, 100));
            DrawMetricRing(ctx, new Point(cx, ringY), ringRadius, strokeW, metric, pct, mode, fgColor, trackColor);

            var pctFt = new FormattedText(
                $"{pct}%",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                pctTypeface,
                pctFontSize,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
            var pctY = ringY + ringRadius + (model.ShowMetricLabelInMedium ? 7 : 10);
            ctx.DrawText(pctFt, new Point(cx - pctFt.Width * 0.5, pctY));

            if (model.ShowMetricLabelInMedium)
            {
                var lblFt = new FormattedText(
                    MultiDashboardModel.GetShortName(metric),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    labelTypeface,
                    10.5,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62)));
                ctx.DrawText(lblFt, new Point(cx - lblFt.Width * 0.5, pctY + pctFt.Height + 1));
            }
        }
    }

    private void RenderLargeList(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var padX = Math.Clamp(w * 0.055, 18, 24);
        var padY = Math.Clamp(h * 0.045, 12, 18);
        const int rowCount = 4;
        var rowH = (h - padY * 2) / rowCount;

        var divPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.22)), 0.8);
        var nameTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);
        var pctTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);

        var capsuleW = Math.Clamp(w * 0.19, 54, 72);
        var capsuleH = Math.Clamp(rowH * 0.19, 11, 14);

        for (var i = 0; i < rowCount; i++)
        {
            var top = padY + i * rowH;
            var cy = top + rowH * 0.5;

            if (i > 0)
            {
                var divY = Math.Floor(top) + 0.5;
                ctx.DrawLine(divPen, new Point(padX, divY), new Point(w - padX, divY));
            }

            var metric = model.GetSlot(i);
            var pct = (int)Math.Round(Math.Clamp(percents[i], 0, 100));

            DrawMetricGlyph(ctx, metric, new Point(padX + 12, cy), 18, fgBrush, pct);

            var capX = w - padX - capsuleW;
            var capY = cy - capsuleH * 0.5;
            DrawCapsuleMeter(ctx, new Rect(capX, capY, capsuleW, capsuleH), metric, pct, mode, fgColor, trackColor);

            var pctFt = new FormattedText(
                $"{pct}%",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                pctTypeface,
                13.5,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.86)));
            ctx.DrawText(pctFt, new Point(capX - 10 - pctFt.Width, cy - pctFt.Height * 0.5));

            var nameMaxW = Math.Max(48, capX - 10 - pctFt.Width - (padX + 34) - 8);
            var nameFt = new FormattedText(
                MultiDashboardModel.GetDisplayName(metric),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                nameTypeface,
                14.0,
                fgBrush)
            {
                MaxTextWidth = nameMaxW,
                MaxTextHeight = 22.0,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(nameFt, new Point(padX + 34, cy - nameFt.Height * 0.5));
        }
    }

    private void DrawMetricRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        MetricType metric, int percent, VisualMode mode, Color fgColor, Color trackColor)
    {
        var trackPen = new Pen(new SolidColorBrush(trackColor), strokeW);
        ctx.DrawEllipse(null, trackPen, center, radius, radius);

        var ringColor = ResolveMetricColor(metric, percent, mode, fgColor);
        var pct = Math.Clamp(percent, 0, 100);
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

        DrawMetricGlyph(ctx, metric, center, radius * 0.92, new SolidColorBrush(fgColor), pct);
    }

    private void DrawCapsuleMeter(
        DrawingContext ctx, Rect rect, MetricType metric, int percent,
        VisualMode mode, Color fgColor, Color trackColor)
    {
        var r = rect.Height * 0.5;
        ctx.DrawRectangle(new SolidColorBrush(trackColor), null, new RoundedRect(rect, r));
        var outlinePen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.34)), 1.2);
        ctx.DrawRectangle(null, outlinePen, new RoundedRect(rect, r));

        var pad = 2.2;
        var innerW = Math.Max(0, rect.Width - pad * 2);
        var innerH = Math.Max(0, rect.Height - pad * 2);
        var pct = Math.Clamp(percent, 0, 100);
        if (pct > 0 && innerW > 1 && innerH > 1)
        {
            var fillW = Math.Max(innerH, innerW * (pct / 100.0));
            fillW = Math.Min(fillW, innerW);
            var fillColor = ResolveMetricColor(metric, pct, mode, fgColor);
            ctx.DrawRectangle(
                new SolidColorBrush(fillColor),
                null,
                new RoundedRect(new Rect(rect.X + pad, rect.Y + pad, fillW, innerH), innerH * 0.5));
        }
    }

    private Color ResolveMetricColor(MetricType metric, int percent, VisualMode mode, Color monoFg)
    {
        if (mode != VisualMode.FullColor)
            return monoFg;

        if (model.ColorMode == DashboardColorMode.MetricAccent)
        {
            return metric switch
            {
                MetricType.CpuUsage => Color.Parse("#0A84FF"),
                MetricType.RamUsage => Color.Parse("#30D158"),
                MetricType.DiskUsage => Color.Parse("#BF5AF2"),
                MetricType.NetworkUsage => Color.Parse("#FF9F0A"),
                MetricType.BatteryLevel => percent <= 20 ? Color.Parse("#FF453A") : Color.Parse("#30D158"),
                _ => Color.Parse("#0A84FF"),
            };
        }

        if (metric == MetricType.BatteryLevel)
        {
            if (percent <= 20) return Color.Parse("#FF453A");
            if (percent <= 35) return Color.Parse("#FFD60A");
            return Color.Parse("#30D158");
        }

        if (percent > 85) return Color.Parse("#FF453A");
        if (percent > 60) return Color.Parse("#FFD60A");
        return Color.Parse("#30D158");
    }

    private static void DrawMetricGlyph(
        DrawingContext ctx, MetricType metric, Point c, double size, IBrush brush, int percent)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var s = size;

        switch (metric)
        {
            case MetricType.CpuUsage:
            {
                var outer = new Rect(c.X - 0.29 * s, c.Y - 0.29 * s, 0.58 * s, 0.58 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(outer, 0.07 * s));

                var core = new Rect(c.X - 0.11 * s, c.Y - 0.11 * s, 0.22 * s, 0.22 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(core, 0.03 * s));

                double[] offsets = [-0.11 * s, 0.11 * s];
                foreach (var o in offsets)
                {
                    ctx.DrawLine(pen, new Point(c.X + o, c.Y - 0.29 * s), new Point(c.X + o, c.Y - 0.42 * s));
                    ctx.DrawLine(pen, new Point(c.X + o, c.Y + 0.29 * s), new Point(c.X + o, c.Y + 0.42 * s));
                    ctx.DrawLine(pen, new Point(c.X - 0.29 * s, c.Y + o), new Point(c.X - 0.42 * s, c.Y + o));
                    ctx.DrawLine(pen, new Point(c.X + 0.29 * s, c.Y + o), new Point(c.X + 0.42 * s, c.Y + o));
                }
                break;
            }
            case MetricType.RamUsage:
            {
                // Sleek SF Symbols-style horizontal RAM module (DIMM) matching CPU/Disk stroke weight
                var body = new Rect(c.X - 0.40 * s, c.Y - 0.21 * s, 0.80 * s, 0.38 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.07 * s));

                var innerPen = new Pen(brush, Math.Max(1.2, stroke * 0.88), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                double[] chipXs = [-0.18 * s, 0.18 * s];
                foreach (var cx in chipXs)
                {
                    var chip = new Rect(c.X + cx - 0.11 * s, c.Y - 0.11 * s, 0.22 * s, 0.18 * s);
                    ctx.DrawRectangle(null, innerPen, new RoundedRect(chip, 0.03 * s));
                }

                double[] pinXs = [-0.27 * s, -0.09 * s, 0.09 * s, 0.27 * s];
                foreach (var px in pinXs)
                    ctx.DrawLine(pen, new Point(c.X + px, c.Y + 0.17 * s), new Point(c.X + px, c.Y + 0.29 * s));
                break;
            }
            case MetricType.DiskUsage:
            {
                var body = new Rect(c.X - 0.40 * s, c.Y - 0.27 * s, 0.80 * s, 0.54 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.10 * s));
                ctx.DrawLine(pen, new Point(c.X - 0.40 * s, c.Y + 0.04 * s), new Point(c.X + 0.40 * s, c.Y + 0.04 * s));
                var dotR = Math.Max(0.95, 0.04 * s);
                ctx.DrawEllipse(brush, null, new Point(c.X + 0.22 * s, c.Y + 0.155 * s), dotR, dotR);
                break;
            }
            case MetricType.NetworkUsage:
            {
                var upX = c.X - 0.21 * s;
                var dnX = c.X + 0.21 * s;
                var topY = c.Y - 0.30 * s;
                var botY = c.Y + 0.30 * s;
                var wingX = 0.12 * s;
                var wingY = 0.15 * s;

                ctx.DrawLine(pen, new Point(upX, botY), new Point(upX, topY));
                ctx.DrawLine(pen, new Point(upX - wingX, topY + wingY), new Point(upX, topY));
                ctx.DrawLine(pen, new Point(upX + wingX, topY + wingY), new Point(upX, topY));

                ctx.DrawLine(pen, new Point(dnX, topY), new Point(dnX, botY));
                ctx.DrawLine(pen, new Point(dnX - wingX, botY - wingY), new Point(dnX, botY));
                ctx.DrawLine(pen, new Point(dnX + wingX, botY - wingY), new Point(dnX, botY));
                break;
            }
            case MetricType.BatteryLevel:
            {
                var body = new Rect(c.X - 0.40 * s, c.Y - 0.22 * s, 0.72 * s, 0.44 * s);
                ctx.DrawRectangle(null, pen, new RoundedRect(body, 0.08 * s));

                var nub = new Rect(c.X + 0.37 * s, c.Y - 0.10 * s, 0.05 * s, 0.20 * s);
                ctx.DrawRectangle(brush, null, new RoundedRect(nub, 0.02 * s));

                if (percent > 0)
                {
                    var inset = stroke * 1.15;
                    var inner = body.Deflate(inset);
                    if (inner.Width > 1 && inner.Height > 1)
                    {
                        var ratio = Math.Clamp(percent / 100.0, 0.12, 1.0);
                        var fill = new Rect(inner.X, inner.Y, inner.Width * ratio, inner.Height);
                        ctx.DrawRectangle(brush, null, new RoundedRect(fill, Math.Max(1.0, 0.03 * s)));
                    }
                }
                break;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        UpdateSubscription();
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
