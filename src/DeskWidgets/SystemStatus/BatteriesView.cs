using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed class BatteriesView : FixedWidgetBase<BatteriesModel>
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    /// <summary>
    /// Exact macOS 27 Golden Gate Batteries: rings and list float directly over Liquid Glass.
    /// </summary>
    public override bool UsesGlassFrameInColorful => true;

    private BatteriesModel model => Model;
    private bool disposed => IsDisposed;
    private IReadOnlyList<BatteryDevice> devices;
    private int refreshInFlight;

    public BatteriesView() : this(new BatteriesModel()) { }

    public BatteriesView(BatteriesModel model) : base(model)
    {
        devices = PowerService.QueryLocalOnly();
        RegisterTimer(TimeSpan.FromSeconds(15), RefreshDevices);
    }

    protected override void OnAttached() => RefreshDevices();

    protected override void OnModelUpdated(BatteriesModel previous, BatteriesModel current, WidgetLayout layout)
        => RefreshDevices();

    private void RefreshDevices()
    {
        if (disposed) return;
        if (Interlocked.CompareExchange(ref refreshInFlight, 1, 0) != 0) return;

        var includePeripherals = model.ShowPeripherals;
        _ = Task.Run(async () =>
        {
            try
            {
                var next = await PowerService.QueryDevicesAsync(includePeripherals).ConfigureAwait(false);
                if (disposed) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (disposed) return;
                    devices = next;
                    InvalidateVisual();
                }, DispatcherPriority.Background);
            }
            catch
            {
                // Keep last known snapshot.
            }
            finally
            {
                Interlocked.Exchange(ref refreshInFlight, 0);
            }
        });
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
                if (devices.Count <= 1 && model.ShowPercentageInSmallSingle)
                    RenderSmallSingle(context, w, h, mode, fgColor, fgBrush, trackColor);
                else
                    RenderSmallGrid2x2(context, w, h, mode, fgColor, fgBrush, trackColor);
                break;

            case DiscreteSize.Medium4x2:
                RenderMediumRow4(context, w, h, mode, fgColor, fgBrush, trackColor);
                break;

            default:
                RenderLargeList(context, w, h, mode, fgColor, fgBrush, trackColor);
                break;
        }
    }

    private void RenderSmallSingle(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var pad = Math.Clamp(Math.Min(w, h) * 0.085, 13, 18);
        if (devices.Count == 0)
        {
            var ringR = Math.Min(w, h) * 0.195;
            var ringC = new Point(pad + ringR, pad + ringR);
            var sw = Math.Clamp(ringR * 0.18, 5.0, 8.0);
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), sw), ringC, ringR, ringR);
            DrawDeviceGlyph(ctx, DeviceKind.Laptop, ringC, ringR * 0.92, new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.55)));
            var emptyFt = new FormattedText(
                "--",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                Math.Clamp(Math.Min(w, h) * 0.255, 32, 46),
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.65)));
            ctx.DrawText(emptyFt, new Point(pad - 1, h - pad - emptyFt.Height + 3));
            return;
        }
        var dev = devices[0];

        // Top-left large progress ring (exact match to 1797752811736_d.png)
        var ringRadius = Math.Min(w, h) * 0.195;
        var ringCenter = new Point(pad + ringRadius, pad + ringRadius);
        var strokeW = Math.Clamp(ringRadius * 0.18, 5.0, 8.0);

        DrawBatteryRing(ctx, ringCenter, ringRadius, strokeW, dev, mode, fgColor, trackColor);

        // Bottom-left giant percentage "66%" with soft glass drop shadow
        var pctSize = Math.Clamp(Math.Min(w, h) * 0.255, 32, 46);
        var pctText = $"{dev.Percent}%";
        var pctTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular);
        var pctFt = new FormattedText(pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, pctTypeface, pctSize, new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
        var pctPt = new Point(pad - 1, h - pad - pctFt.Height + 3);
        if (mode == VisualMode.FullColor)
        {
            var sh = new FormattedText(pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, pctTypeface, pctSize, new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)));
            ctx.DrawText(sh, new Point(pctPt.X, pctPt.Y + 1.2));
        }
        ctx.DrawText(pctFt, pctPt);
    }

    private void RenderSmallGrid2x2(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, IBrush fgBrush, Color trackColor)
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
            var dev = i < devices.Count ? devices[i] : null;
            DrawBatteryRing(ctx, new Point(cx, cy), ringRadius, strokeW, dev, mode, fgColor, trackColor);
        }
    }

    private void RenderMediumRow4(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var padX = Math.Clamp(w * 0.055, 16, 24);
        var colW = (w - padX * 2) / 4.0;
        var ringRadius = Math.Min(colW * 0.38, h * 0.235);
        var strokeW = Math.Clamp(ringRadius * 0.18, 4.5, 6.8);
        var ringY = h * 0.41;

        var pctFontSize = Math.Clamp(h * 0.11, 13, 17);
        var pctTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);

        for (var i = 0; i < 4; i++)
        {
            var cx = padX + colW * i + colW * 0.5;
            var dev = i < devices.Count ? devices[i] : null;
            DrawBatteryRing(ctx, new Point(cx, ringY), ringRadius, strokeW, dev, mode, fgColor, trackColor);

            if (dev != null)
            {
                var ft = new FormattedText(
                    $"{dev.Percent}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    pctTypeface,
                    pctFontSize,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
                ctx.DrawText(ft, new Point(cx - ft.Width * 0.5, ringY + ringRadius + 10));
            }
        }
    }

    private void RenderLargeList(
        DrawingContext ctx, double w, double h, VisualMode mode,
        Color fgColor, IBrush fgBrush, Color trackColor)
    {
        var padX = Math.Clamp(w * 0.055, 18, 24);
        var padY = Math.Clamp(h * 0.045, 12, 18);
        var rowCount = 4;
        var rowH = (h - padY * 2) / rowCount;

        var divPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.22)), 0.8);
        var nameTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);
        var pctTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);

        for (var i = 0; i < rowCount; i++)
        {
            var top = padY + i * rowH;
            var cy = top + rowH * 0.5;

            if (i > 0)
            {
                ctx.DrawLine(divPen, new Point(padX, top), new Point(w - padX, top));
            }

            if (i >= devices.Count) continue;
            var dev = devices[i];

            // Left device icon
            DrawDeviceGlyph(ctx, dev.Kind, new Point(padX + 12, cy), 18, fgBrush);

            // Device name
            var nameFt = new FormattedText(
                dev.Name,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                nameTypeface,
                14.0,
                fgBrush)
            {
                MaxTextWidth = Math.Max(60, w - padX * 2 - 120),
                MaxTextHeight = 22.0,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(nameFt, new Point(padX + 34, cy - nameFt.Height * 0.5));

            // Right horizontal capsule battery icon
            var batW = 24.0;
            var batH = 12.0;
            var batX = w - padX - batW - 2;
            var batY = cy - batH * 0.5;
            DrawCapsuleBattery(ctx, new Rect(batX, batY, batW, batH), dev, mode, fgColor);

            // Percentage text to the left of capsule battery
            var pctFt = new FormattedText(
                $"{dev.Percent}%",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                pctTypeface,
                13.5,
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.86)));
            ctx.DrawText(pctFt, new Point(batX - 10 - pctFt.Width, cy - pctFt.Height * 0.5));
        }
    }

    private static void DrawBatteryRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        BatteryDevice? dev, VisualMode mode, Color fgColor, Color trackColor)
    {
        var trackPen = new Pen(new SolidColorBrush(trackColor), strokeW);
        ctx.DrawEllipse(null, trackPen, center, radius, radius);

        if (dev == null) return;

        var ringColor = ResolveChargeColor(dev.Percent, mode, fgColor);
        var pct = Math.Clamp(dev.Percent, 0, 100);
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

        DrawDeviceGlyph(ctx, dev.Kind, center, radius * 0.92, new SolidColorBrush(fgColor));
    }

    private static void DrawCapsuleBattery(DrawingContext ctx, Rect rect, BatteryDevice dev, VisualMode mode, Color fgColor)
    {
        var outlinePen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.50)), 1.2);
        ctx.DrawRectangle(null, outlinePen, new RoundedRect(rect, 3.0));

        // Positive terminal nub
        var nubRect = new RoundedRect(new Rect(rect.Right + 1.5, rect.Y + rect.Height * 0.28, 2.0, rect.Height * 0.44), 1.0);
        ctx.DrawRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.50)), null, nubRect);

        // Inner fill
        var pad = 2.0;
        var innerW = Math.Max(0, (rect.Width - pad * 2) * (Math.Clamp(dev.Percent, 0, 100) / 100.0));
        if (innerW > 0.5)
        {
            var fillColor = ResolveChargeColor(dev.Percent, mode, fgColor);
            ctx.DrawRectangle(
                new SolidColorBrush(fillColor),
                null,
                new RoundedRect(new Rect(rect.X + pad, rect.Y + pad, innerW, rect.Height - pad * 2), 1.5));
        }
    }

    private static Color ResolveChargeColor(int percent, VisualMode mode, Color monoFg)
    {
        if (mode != VisualMode.FullColor)
            return monoFg;

        if (percent <= 20) return Color.Parse("#FF453A");
        if (percent <= 30) return Color.Parse("#FFD60A");
        return Color.Parse("#30D158");
    }

    private static void DrawDeviceGlyph(DrawingContext ctx, DeviceKind kind, Point c, double size, IBrush brush)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        switch (kind)
        {
            case DeviceKind.Headphones:
            {
                var r = size * 0.34;
                var arch = new StreamGeometry();
                using (var gc = arch.Open())
                {
                    gc.BeginFigure(new Point(c.X - r, c.Y + r * 0.15), false);
                    gc.ArcTo(new Point(c.X + r, c.Y + r * 0.15), new Size(r, r * 1.08), 0, false, SweepDirection.Clockwise);
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, arch);
                var cupW = size * 0.17;
                var cupH = size * 0.34;
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X - r - cupW * 0.35, c.Y + r * 0.05, cupW, cupH), cupW * 0.45));
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X + r - cupW * 0.65, c.Y + r * 0.05, cupW, cupH), cupW * 0.45));
                break;
            }
            case DeviceKind.Mouse:
            {
                var mw = size * 0.42;
                var mh = size * 0.64;
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(c.X - mw * 0.5, c.Y - mh * 0.5, mw, mh), mw * 0.48));
                ctx.DrawLine(pen, new Point(c.X, c.Y - mh * 0.32), new Point(c.X, c.Y - mh * 0.10));
                break;
            }
            case DeviceKind.Keyboard:
            {
                var kw = size * 0.80;
                var kh = size * 0.44;
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(c.X - kw * 0.5, c.Y - kh * 0.5, kw, kh), 2.5));
                ctx.DrawLine(pen, new Point(c.X - kw * 0.28, c.Y + kh * 0.18), new Point(c.X + kw * 0.28, c.Y + kh * 0.18));
                break;
            }
            case DeviceKind.Controller:
            {
                var bw = size * 0.84;
                var bh = size * 0.48;
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(c.X - bw * 0.5, c.Y - bh * 0.46, bw, bh), bh * 0.46));
                // Left D-pad cross
                var dcx = c.X - bw * 0.23;
                var dcy = c.Y + bh * 0.02;
                var arm = size * 0.095;
                ctx.DrawLine(pen, new Point(dcx - arm, dcy), new Point(dcx + arm, dcy));
                ctx.DrawLine(pen, new Point(dcx, dcy - arm), new Point(dcx, dcy + arm));
                // Right action buttons
                var br = Math.Max(1.0, size * 0.048);
                ctx.DrawEllipse(brush, null, new Point(c.X + bw * 0.22 - br * 1.4, dcy + br * 0.9), br, br);
                ctx.DrawEllipse(brush, null, new Point(c.X + bw * 0.22 + br * 1.4, dcy - br * 0.9), br, br);
                break;
            }
            default:
            {
                // Clean Apple Laptop / MacBook glyph matching screenshot
                var sw = size * 0.72;
                var sh = size * 0.48;
                var screenRect = new RoundedRect(new Rect(c.X - sw * 0.5, c.Y - sh * 0.58, sw, sh), 2.2);
                ctx.DrawRectangle(null, pen, screenRect);
                var baseY = c.Y + sh * 0.46;
                ctx.DrawLine(new Pen(brush, stroke * 1.25, lineCap: PenLineCap.Round), new Point(c.X - sw * 0.64, baseY), new Point(c.X + sw * 0.64, baseY));
                break;
            }
        }
    }

}
