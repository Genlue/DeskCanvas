using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.DataSources.Bluetooth;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed class BatteriesView : FixedWidgetBase<BatteriesModel>, IWidgetActionHandler
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    /// <summary>
    /// Exact macOS 27 Golden Gate Batteries: rings and list float directly over Liquid Glass.
    /// </summary>
    public override bool UsesGlassFrameInColorful => true;

    private const int MaxDevices = 4;

    private BatteriesModel model => Model;
    private bool disposed => IsDisposed;
    private readonly BluetoothBatteryDataSource bluetooth;
    private Task? pendingStop;
    private IReadOnlyList<BluetoothDeviceInfo> bluetoothSnapshot = [];
    private IReadOnlyList<BatteryDevice> devices;

    private static bool IsZh =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

    public BatteriesView() : this(new BatteriesModel()) { }

    public BatteriesView(BatteriesModel model) : base(model)
    {
        bluetooth = new BluetoothBatteryDataSource(new BluetoothBatteryDataSourceOptions());
        bluetooth.DevicesChanged += OnBluetoothDevicesChanged;
        bluetooth.DiagnosticLogged += OnBluetoothDiagnostic;

        devices = PowerService.QueryLocalOnly();
        RegisterTimer(TimeSpan.FromSeconds(15), RefreshDevices);
    }

    protected override void OnAttached()
    {
        if (!IsPreviewMode)
            StartBluetooth();
        RefreshDevices();
    }

    protected override void OnDetached() => StopBluetooth();

    protected override void OnModelUpdated(BatteriesModel previous, BatteriesModel current, WidgetLayout layout)
        => RebuildDevices();

    protected override void OnDispose()
    {
        bluetooth.DevicesChanged -= OnBluetoothDevicesChanged;
        bluetooth.DiagnosticLogged -= OnBluetoothDiagnostic;
        bluetooth.Dispose();
    }

    /// <summary>
    /// Settings-panel action hook: the "刷新设备列表" button calls this with action=refreshDevices.
    /// </summary>
    public Task<string?> ExecuteWidgetActionAsync(string action, JsonObject? args)
    {
        if (string.Equals(action, "refreshDevices", StringComparison.OrdinalIgnoreCase))
        {
            RefreshDevices();
            if (!IsPreviewMode && bluetooth.State == BluetoothDataSourceState.Running)
                _ = RefreshBluetoothAsync();
            return Task.FromResult<string?>("ok");
        }

        return Task.FromResult<string?>(null);
    }

    private void StartBluetooth()
    {
        if (disposed) return;

        var stop = pendingStop;
        pendingStop = null;
        if (stop is not null && !stop.IsCompleted)
        {
            // Detach/attach happened while the previous stop was draining: wait for it to
            // finish before starting a new watcher session so workers can't overlap.
            _ = RestartAfterStopAsync(stop);
            return;
        }

        StartBluetoothCore();
    }

    private void StartBluetoothCore()
    {
        if (disposed) return;
        try
        {
            bluetooth.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Batteries] bluetooth start failed: {ex.Message}");
        }
    }

    private async Task RestartAfterStopAsync(Task stop)
    {
        try
        {
            await stop.ConfigureAwait(false);
        }
        catch
        {
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (disposed || !IsAttached || IsPreviewMode) return;
            StartBluetoothCore();
        });
    }

    private void StopBluetooth()
    {
        if (bluetooth.State is BluetoothDataSourceState.Running or BluetoothDataSourceState.Faulted)
            pendingStop = bluetooth.StopAsync();
    }

    private async Task RefreshBluetoothAsync()
    {
        try
        {
            await bluetooth.RefreshAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Batteries] bluetooth refresh failed: {ex.Message}");
        }
    }

    private void OnBluetoothDevicesChanged(object? sender, BluetoothDevicesChangedEventArgs e)
    {
        var snapshot = e.Devices;
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            bluetoothSnapshot = snapshot;
            RebuildDevices();
        }, DispatcherPriority.Background);
    }

    private void OnBluetoothDiagnostic(object? sender, string line)
        => Debug.WriteLine($"[Batteries] {line}");

    /// <summary>
    /// Timer / model-refresh entry point: host battery percentage and remaining time drift on
    /// their own, while Bluetooth peripherals are pushed by the event-driven data source.
    /// </summary>
    private void RefreshDevices() => RebuildDevices();

    /// <summary>Combines the host laptop battery with the latest Bluetooth peripheral snapshot.</summary>
    private void RebuildDevices()
    {
        if (disposed) return;

        var next = new List<BatteryDevice>(MaxDevices);
        try
        {
            foreach (var local in PowerService.QueryLocalOnly())
            {
                if (next.Count >= MaxDevices) break;
                next.Add(local);
            }
        }
        catch
        {
            // Keep going with peripherals.
        }

        if (model.ShowPeripherals)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var local in next)
                seen.Add(local.Name);

            foreach (var device in bluetoothSnapshot)
            {
                if (next.Count >= MaxDevices) break;
                if (!device.IsConnected) continue;
                if (device.BatteryLevel is not int level || level is < 0 or > 100) continue;
                if (string.IsNullOrWhiteSpace(device.Name)) continue;
                if (!seen.Add(device.Name)) continue;

                next.Add(new BatteryDevice(device.Name, level, false, ResolveDeviceKind(device), -1));
            }
        }

        devices = next;
        InvalidateVisual();
    }

    private DeviceKind ResolveDeviceKind(BluetoothDeviceInfo device)
    {
        var overrides = model.DeviceTypeOverrides;
        if (overrides is not null)
        {
            var name = device.Name;
            if (overrides.TryGetValue(name, out var mapped)) return mapped;
            var trimmed = name.Trim();
            if (trimmed.Length > 0 && overrides.TryGetValue(trimmed, out mapped)) return mapped;
            foreach (var pair in overrides)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pair.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
        }

        return device.DeviceType switch
        {
            BluetoothDeviceType.Headset => DeviceKind.Headphones,
            BluetoothDeviceType.Mouse => DeviceKind.Mouse,
            BluetoothDeviceType.Keyboard => DeviceKind.Keyboard,
            BluetoothDeviceType.Gamepad => DeviceKind.Controller,
            // CoD / Appearance could not classify it: fall back to the name keyword heuristics
            // (keeps phones and Chinese-named accessories recognizable).
            _ => PowerService.InferDeviceKind(device.Name),
        };
    }

    // ==================== Remaining time / charging copy ====================

    /// <summary>
    /// Estimated remaining time for the host laptop battery while discharging.
    /// Returns null when ShowRemainingTime is off, while charging (the bolt badge already
    /// indicates charging), or when no estimate is available.
    /// </summary>
    private string? RemainingCaption(BatteryDevice dev)
    {
        if (!model.ShowRemainingTime || dev.IsCharging) return null;

        if (dev.Kind != DeviceKind.Laptop || dev.RemainingMinutes <= 0)
            return null;

        var hours = dev.RemainingMinutes / 60;
        var mins = dev.RemainingMinutes % 60;
        if (IsZh)
            return hours > 0 ? $"剩余 {hours}小时{mins}分" : $"剩余 {mins}分";
        return hours > 0 ? $"{hours}h {mins}m left" : $"{mins}m left";
    }

    private static FormattedText MakeCaption(string text, double fontSize, Color color, double maxWidth, int maxLines = 1, FontWeight weight = FontWeight.Medium, TextAlignment alignment = TextAlignment.Left)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            fontSize,
            new SolidColorBrush(color))
        {
            TextAlignment = alignment,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = maxLines;
        }
        return ft;
    }

    // ==================== Rendering ====================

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
            if (model.ShowPercentage)
            {
                var emptyFt = new FormattedText(
                    "--",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                    Math.Clamp(Math.Min(w, h) * 0.255, 32, 46),
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.65)));
                ctx.DrawText(emptyFt, new Point(pad - 1, h - pad - emptyFt.Height + 3));
            }
            return;
        }
        var dev = devices[0];

        // Top-left large progress ring (exact match to 1797752811736_d.png)
        var ringRadius = Math.Min(w, h) * 0.195;
        var ringCenter = new Point(pad + ringRadius, pad + ringRadius);
        var strokeW = Math.Clamp(ringRadius * 0.18, 5.0, 8.0);

        DrawBatteryRing(ctx, ringCenter, ringRadius, strokeW, dev, mode, fgColor, trackColor);

        // Single-device hero ring: a larger charging coin pinned to the top of the ring.
        if (dev.IsCharging)
        {
            DrawChargingBadge(
                ctx,
                RingBadgeCenter(ringCenter, ringRadius),
                Math.Clamp(ringRadius * 0.54, 16.0, 24.0),
                mode,
                fgColor);
        }

        var caption = RemainingCaption(dev);

        if (model.ShowPercentage)
        {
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

            if (!string.IsNullOrEmpty(caption))
            {
                // Compact caption beside the ring, bottom-aligned with the percentage baseline.
                var capSize = Math.Clamp(Math.Min(w, h) * 0.068, 9.5, 12.0);
                var textLeft = pad + ringRadius * 2 + Math.Clamp(w * 0.04, 6, 10);
                var textW = Math.Max(20, w - pad - textLeft);
                var capFt = MakeCaption(caption, capSize, WidgetHelper.WithAlpha(fgColor, 0.82), textW, maxLines: 2);
                var minCapY = pad + ringRadius * 2 + 2;
                var maxCapY = h - pad - capFt.Height;
                var capY = Math.Min(maxCapY, Math.Max(minCapY, maxCapY - 2));
                ctx.DrawText(capFt, new Point(textLeft, capY));
            }
        }
        else if (!string.IsNullOrEmpty(caption))
        {
            // Percentage hidden: let the remaining-time caption own the bottom-left hero slot.
            var capSize = Math.Clamp(Math.Min(w, h) * 0.115, 13.0, 17.0);
            var capFt = MakeCaption(caption, capSize, WidgetHelper.WithAlpha(fgColor, 0.90), Math.Max(40, w - pad * 2), maxLines: 2, weight: FontWeight.Medium);
            ctx.DrawText(capFt, new Point(pad, h - pad - capFt.Height + 2));
        }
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
            var ringCenter = new Point(cx, cy);
            DrawBatteryRing(ctx, ringCenter, ringRadius, strokeW, dev, mode, fgColor, trackColor);
            // Multi-device 2×2 mini rings: compact coin scaled to the ring radius, kept inside its cell.
            if (dev is { IsCharging: true })
            {
                DrawChargingBadge(
                    ctx,
                    RingBadgeCenter(ringCenter, ringRadius),
                    Math.Clamp(ringRadius * 0.48, 11.0, 17.0),
                    mode,
                    fgColor);
            }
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
            var ringCenter = new Point(cx, ringY);
            DrawBatteryRing(ctx, ringCenter, ringRadius, strokeW, dev, mode, fgColor, trackColor);
            // Multi-device row: compact coin at the top of each ring, clear of the percent text below.
            if (dev is { IsCharging: true })
            {
                DrawChargingBadge(
                    ctx,
                    RingBadgeCenter(ringCenter, ringRadius),
                    Math.Clamp(ringRadius * 0.48, 11.0, 17.0),
                    mode,
                    fgColor);
            }
            if (dev == null) continue;

            var textY = ringY + ringRadius + 10;
            if (model.ShowPercentage)
            {
                var ft = new FormattedText(
                    $"{dev.Percent}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    pctTypeface,
                    pctFontSize,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94)));
                ctx.DrawText(ft, new Point(cx - ft.Width * 0.5, textY));
                textY += ft.Height + 1;
            }

            var caption = RemainingCaption(dev);
            if (!string.IsNullOrEmpty(caption) && textY + 10 <= h - 2)
            {
                var capSize = model.ShowPercentage
                    ? Math.Clamp(h * 0.058, 9.0, 10.5)
                    : Math.Clamp(h * 0.075, 11.0, 13.5);
                var availW = Math.Max(30, colW - 10);
                var capFt = MakeCaption(
                    caption, capSize, WidgetHelper.WithAlpha(fgColor, 0.76), availW,
                    maxLines: 1, weight: FontWeight.Normal, alignment: TextAlignment.Center);
                var capY = Math.Min(textY, h - capFt.Height - 1);
                ctx.DrawText(capFt, new Point(cx - availW * 0.5, capY));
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

            // Left device icon + charging coin pinned to its lower-right corner (always shown
            // while charging, even when ShowRemainingTime hides the caption below the name).
            var iconCenter = new Point(padX + 12, cy);
            DrawDeviceGlyph(ctx, dev.Kind, iconCenter, 18, fgBrush);
            if (dev.IsCharging)
            {
                DrawChargingBadge(
                    ctx,
                    new Point(iconCenter.X + 8.0, iconCenter.Y + 8.0),
                    11.0,
                    mode,
                    fgColor);
            }

            // Right horizontal capsule battery icon
            var batW = 24.0;
            var batH = 12.0;
            var batX = w - padX - batW - 2;
            var batY = cy - batH * 0.5;
            DrawCapsuleBattery(ctx, new Rect(batX, batY, batW, batH), dev, mode, fgColor);

            // Percentage text to the left of capsule battery (hidden when ShowPercentage is off)
            var pctSpace = 0.0;
            if (model.ShowPercentage)
            {
                var pctFt = new FormattedText(
                    $"{dev.Percent}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    pctTypeface,
                    13.5,
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.86)));
                ctx.DrawText(pctFt, new Point(batX - 10 - pctFt.Width, cy - pctFt.Height * 0.5));
                pctSpace = pctFt.Width + 10;
            }

            var nameX = padX + 34;
            var textMaxW = Math.Max(40, batX - pctSpace - 8 - nameX);

            var caption = RemainingCaption(dev);
            var nameMaxH = caption != null ? rowH * 0.5 : 22.0;
            var nameFt = new FormattedText(
                dev.Name,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                nameTypeface,
                14.0,
                fgBrush)
            {
                MaxTextWidth = textMaxW,
                MaxTextHeight = Math.Max(18, nameMaxH),
                Trimming = TextTrimming.CharacterEllipsis,
            };

            if (caption == null)
            {
                ctx.DrawText(nameFt, new Point(nameX, cy - nameFt.Height * 0.5));
                continue;
            }

            var capSize = 10.5;
            var capFt = MakeCaption(caption, capSize, WidgetHelper.WithAlpha(fgColor, 0.66), textMaxW, maxLines: 1, weight: FontWeight.Normal);

            var nameH = nameFt.Height;
            var gap = 1.0;
            var capH = capFt.Height;
            var blockTop = cy - (nameH + gap + capH) * 0.5;
            ctx.DrawText(nameFt, new Point(nameX, blockTop));
            ctx.DrawText(capFt, new Point(nameX, blockTop + nameH + gap));
        }
    }

    private static void DrawBatteryRing(
        DrawingContext ctx, Point center, double radius, double strokeW,
        BatteryDevice? dev, VisualMode mode, Color fgColor, Color trackColor)
    {
        var trackPen = new Pen(new SolidColorBrush(trackColor), strokeW);
        ctx.DrawEllipse(null, trackPen, center, radius, radius);

        if (dev == null) return;

        var ringColor = ResolveChargeColor(dev.Percent, dev.IsCharging, mode, fgColor);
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

    private static readonly Color ChargingGreen = Color.Parse("#30D158");

    // Upright lightning-bolt silhouette normalised to height = 1 and centred on the origin.
    // It is 180°-rotationally symmetric (top tip ↔ bottom tip, shoulders ↔ shoulders), so the
    // bolt reads as vertical; every caller scales X and Y by the same factor.
    private static readonly (double X, double Y)[] BoltShape =
    [
        ( 0.093, -0.500), // top tip
        (-0.280,  0.111), // upper-left shoulder
        (-0.062,  0.111), // upper-left inner notch
        (-0.093,  0.500), // bottom tip
        ( 0.280, -0.111), // lower-right shoulder
        ( 0.062, -0.111), // lower-right inner notch
    ];

    /// <summary>
    /// Top center (12 o'clock) of a progress ring — the anchor shared by the single-device hero
    /// badge and the compact multi-device ring badges.
    /// </summary>
    private static Point RingBadgeCenter(Point ringCenter, double ringRadius)
    {
        return new Point(ringCenter.X, ringCenter.Y - ringRadius);
    }

    /// <summary>
    /// Draws the charging coin: a filled circular badge with an upright bolt cut into its centre.
    /// The coin gives the bolt its own backdrop so it never fuses with a same-colored ring arc,
    /// and its thin contour keeps the disc separated from the ring underneath.
    /// </summary>
    private static void DrawChargingBadge(DrawingContext ctx, Point center, double diameter, VisualMode mode, Color fgColor)
    {
        if (diameter <= 0) return;

        var radius = diameter * 0.5;
        var discColor = mode == VisualMode.FullColor ? ChargingGreen : fgColor;
        var luminance = (0.299 * discColor.R + 0.587 * discColor.G + 0.114 * discColor.B) / 255.0;
        var lightDisc = luminance > 0.62;
        var boltColor = lightDisc ? Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1E) : Colors.White;
        var edgeColor = mode == VisualMode.FullColor || lightDisc
            ? Color.FromArgb(0x59, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        var edgePen = new Pen(new SolidColorBrush(edgeColor), Math.Clamp(diameter * 0.07, 1.0, 1.5));

        ctx.DrawEllipse(new SolidColorBrush(discColor), edgePen, center, radius, radius);
        DrawChargingBolt(ctx, center, diameter * 0.62, new SolidColorBrush(boltColor));
    }

    /// <summary>
    /// Draws an upright lightning bolt centred on <paramref name="center"/> with the requested
    /// total height. Width follows the silhouette's fixed aspect ratio (uniform scale only — no
    /// anisotropic stretch, skew or rotation), and corners are rounded with a round-joined stroke
    /// of the same brush so the final visual height still equals <paramref name="height"/>.
    /// </summary>
    private static void DrawChargingBolt(DrawingContext ctx, Point center, double height, IBrush brush)
    {
        if (height <= 0) return;

        var cornerStroke = Math.Clamp(height * 0.13, 0.9, 2.0);
        var scale = Math.Max(0.5, height - cornerStroke);

        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            gc.BeginFigure(new Point(center.X + BoltShape[0].X * scale, center.Y + BoltShape[0].Y * scale), true);
            for (var i = 1; i < BoltShape.Length; i++)
                gc.LineTo(new Point(center.X + BoltShape[i].X * scale, center.Y + BoltShape[i].Y * scale));
            gc.EndFigure(true);
        }

        var cornerPen = new Pen(brush, cornerStroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        ctx.DrawGeometry(brush, cornerPen, geo);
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
            var fillColor = ResolveChargeColor(dev.Percent, dev.IsCharging, mode, fgColor);
            ctx.DrawRectangle(
                new SolidColorBrush(fillColor),
                null,
                new RoundedRect(new Rect(rect.X + pad, rect.Y + pad, innerW, rect.Height - pad * 2), 1.5));
        }
    }

    private static Color ResolveChargeColor(int percent, bool isCharging, VisualMode mode, Color monoFg)
    {
        if (mode != VisualMode.FullColor)
            return monoFg;

        if (isCharging)
            return Color.Parse("#30D158"); // charging is always healthy green, even below 20%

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
            case DeviceKind.Phone:
            {
                // Smartphone outline with speaker slot + home indicator.
                var pw = size * 0.44;
                var ph = size * 0.74;
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(c.X - pw * 0.5, c.Y - ph * 0.5, pw, ph), pw * 0.24));
                var linePen = new Pen(brush, Math.Max(1.1, stroke * 0.85), lineCap: PenLineCap.Round);
                ctx.DrawLine(linePen, new Point(c.X - pw * 0.13, c.Y - ph * 0.36), new Point(c.X + pw * 0.13, c.Y - ph * 0.36));
                ctx.DrawLine(linePen, new Point(c.X - pw * 0.16, c.Y + ph * 0.37), new Point(c.X + pw * 0.16, c.Y + ph * 0.37));
                break;
            }
            case DeviceKind.Other:
            {
                // Generic accessory: rounded tile with a status dot and baseline mark.
                var ow = size * 0.62;
                var oh = size * 0.62;
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(c.X - ow * 0.5, c.Y - oh * 0.5, ow, oh), ow * 0.26));
                var dotR = Math.Max(1.2, size * 0.075);
                ctx.DrawEllipse(brush, null, new Point(c.X, c.Y - oh * 0.10), dotR, dotR);
                var linePen = new Pen(brush, Math.Max(1.1, stroke * 0.85), lineCap: PenLineCap.Round);
                ctx.DrawLine(linePen, new Point(c.X - ow * 0.18, c.Y + oh * 0.20), new Point(c.X + ow * 0.18, c.Y + oh * 0.20));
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
