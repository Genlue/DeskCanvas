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

public sealed class ControlCenterView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSuspendable, IWidgetSurfaceHints, IWidgetActivityConsumer, IDisposable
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

    private enum HitKind { Toggle, Slider, AudioOutput }

    private sealed record HitZone(
        Rect Bounds,
        ControlItemType ItemType,
        HitKind Kind,
        bool IsVerticalSlider = false,
        Rect LeadingIconRect = default);

    private ControlCenterModel model;
    private readonly IWidgetSession? session;
    private readonly DispatcherTimer pollTimer;

    private ControlSnapshot snapshot;
    private readonly List<HitZone> hitZones = new(12);
    private HitZone? hoveredZone;
    private HitZone? draggingSlider;
    private DateTime suppressPollUntilUtc = DateTime.MinValue;
    private DateTime lastDragWriteUtc = DateTime.MinValue;

    private bool renderActive;
    private bool isSuspended;
    private bool isAttached;
    private bool disposed;

    public ControlCenterView() : this(new ControlCenterModel(), null) { }

    public ControlCenterView(ControlCenterModel model, IWidgetSession? session = null)
    {
        this.model = model ?? new ControlCenterModel();
        this.session = session;
        renderActive = session?.Activity.RenderActive ?? true;
        snapshot = ControlSnapshot.CreatePreview();

        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        pollTimer.Tick += (_, _) => RefreshSnapshot(forceSlowQueries: false);

        Classes.Add("Flush");
        Margin = new Thickness(0);

        AttachedToVisualTree += (_, _) =>
        {
            isAttached = true;
            RefreshSnapshot(forceSlowQueries: true);
            UpdateTimer();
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
                var updated = settings.Deserialize<ControlCenterModel>();
                if (updated != null)
                    model = updated;
            }
            catch { }
        }

        RefreshSnapshot(forceSlowQueries: false);
        InvalidateVisual();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (session == null) return;
        var wasActive = renderActive;
        renderActive = activity.RenderActive;
        UpdateTimer();
        if (!wasActive && renderActive)
            RefreshSnapshot(forceSlowQueries: false);
    }

    public void Suspend()
    {
        isSuspended = true;
        UpdateTimer();
    }

    public void Resume()
    {
        isSuspended = false;
        RefreshSnapshot(forceSlowQueries: true);
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        var wanted = isAttached && !isSuspended && renderActive && !disposed;
        if (wanted && !pollTimer.IsEnabled)
            pollTimer.Start();
        else if (!wanted && pollTimer.IsEnabled)
            pollTimer.Stop();
    }

    private void RefreshSnapshot(bool forceSlowQueries)
    {
        if (disposed || draggingSlider != null) return;
        if (!forceSlowQueries && DateTime.UtcNow < suppressPollUntilUtc) return;

        _ = Task.Run(() =>
        {
            var next = ControlCenterService.Shared.GetSnapshot(forceSlowQueries);
            if (disposed) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed || draggingSlider != null) return;
                if (!forceSlowQueries && DateTime.UtcNow < suppressPollUntilUtc) return;
                snapshot = next;
                InvalidateVisual();
            }, DispatcherPriority.Background);
        });
    }

    private void ScheduleDebouncedRefresh()
    {
        suppressPollUntilUtc = DateTime.UtcNow.AddMilliseconds(750);
        _ = Task.Run(async () =>
        {
            await Task.Delay(800);
            if (!disposed && isAttached && !isSuspended)
                RefreshSnapshot(forceSlowQueries: true);
        });
    }

    private HitZone? HitTest(Point pos)
    {
        for (var i = hitZones.Count - 1; i >= 0; i--)
        {
            if (hitZones[i].Bounds.Contains(pos))
                return hitZones[i];
        }
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (draggingSlider != null)
        {
            e.Handled = true;
            ApplySliderPoint(draggingSlider, pos, commit: false);
            return;
        }

        var hit = HitTest(pos);
        if (hit != hoveredZone)
        {
            hoveredZone = hit;
            Cursor = hit != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (draggingSlider == null && hoveredZone != null)
        {
            hoveredZone = null;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetCurrentPoint(this);
        var pos = pt.Position;
        var hit = HitTest(pos);
        if (hit == null) return;

        if (pt.Properties.IsRightButtonPressed && hit.Kind == HitKind.AudioOutput)
        {
            e.Handled = true;
            ShowAudioOutputMenu();
            return;
        }

        if (!pt.Properties.IsLeftButtonPressed) return;
        e.Handled = true;

        if (hit.Kind == HitKind.Slider)
        {
            if (hit.ItemType == ControlItemType.Volume &&
                hit.LeadingIconRect.Width > 0 &&
                hit.LeadingIconRect.Contains(pos))
            {
                ToggleVolumeMute();
                return;
            }

            draggingSlider = hit;
            e.Pointer.Capture(this);
            ApplySliderPoint(hit, pos, commit: true);
            return;
        }

        if (hit.Kind == HitKind.AudioOutput)
        {
            CycleAudioOutput();
            return;
        }

        TriggerToggle(hit.ItemType);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (draggingSlider == null) return;

        e.Handled = true;
        var zone = draggingSlider;
        draggingSlider = null;
        e.Pointer.Capture(null);
        ApplySliderPoint(zone, e.GetPosition(this), commit: true);
        ScheduleDebouncedRefresh();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (draggingSlider != null)
        {
            draggingSlider = null;
            ScheduleDebouncedRefresh();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var hit = HitTest(e.GetPosition(this));
        if (hit is not { Kind: HitKind.Slider }) return;

        e.Handled = true;
        var step = Math.Clamp(model.WheelStep, 1, 10);
        var delta = e.Delta.Y > 0 ? step : (e.Delta.Y < 0 ? -step : 0);
        if (delta == 0) return;

        if (hit.ItemType == ControlItemType.Brightness)
        {
            var next = Math.Clamp(snapshot.Brightness + delta, 0, 100);
            ApplySliderValue(ControlItemType.Brightness, next, forceWrite: true);
        }
        else if (hit.ItemType == ControlItemType.Volume)
        {
            var next = Math.Clamp(snapshot.Volume + delta, 0, 100);
            ApplySliderValue(ControlItemType.Volume, next, forceWrite: true);
        }
        ScheduleDebouncedRefresh();
    }

    private void ApplySliderPoint(HitZone zone, Point pos, bool commit)
    {
        double t;
        if (zone.IsVerticalSlider)
        {
            t = 1.0 - (pos.Y - zone.Bounds.Y) / Math.Max(1.0, zone.Bounds.Height);
        }
        else
        {
            t = (pos.X - zone.Bounds.X) / Math.Max(1.0, zone.Bounds.Width);
        }

        var pct = Math.Round(Math.Clamp(t, 0.0, 1.0) * 100.0);
        ApplySliderValue(zone.ItemType, pct, forceWrite: commit);
    }

    private void ApplySliderValue(ControlItemType type, double percent, bool forceWrite)
    {
        if (type == ControlItemType.Brightness)
        {
            snapshot = new ControlSnapshot
            {
                Brightness = percent,
                BrightnessSupported = snapshot.BrightnessSupported,
                Volume = snapshot.Volume,
                IsMuted = snapshot.IsMuted,
                MicVolume = snapshot.MicVolume,
                IsMicMuted = snapshot.IsMicMuted,
                HasMicrophone = snapshot.HasMicrophone,
                AudioDevices = snapshot.AudioDevices,
                CurrentAudioName = snapshot.CurrentAudioName,
                IsWifiEnabled = snapshot.IsWifiEnabled,
                IsWifiConnected = snapshot.IsWifiConnected,
                WifiSubtitle = snapshot.WifiSubtitle,
                IsBluetoothEnabled = snapshot.IsBluetoothEnabled,
                BluetoothSubtitle = snapshot.BluetoothSubtitle,
                IsSystemDarkMode = snapshot.IsSystemDarkMode,
                AreDesktopIconsVisible = snapshot.AreDesktopIconsVisible,
            };
        }
        else if (type == ControlItemType.Volume)
        {
            snapshot = new ControlSnapshot
            {
                Brightness = snapshot.Brightness,
                BrightnessSupported = snapshot.BrightnessSupported,
                Volume = percent,
                IsMuted = percent <= 0.5 && snapshot.IsMuted,
                MicVolume = snapshot.MicVolume,
                IsMicMuted = snapshot.IsMicMuted,
                HasMicrophone = snapshot.HasMicrophone,
                AudioDevices = snapshot.AudioDevices,
                CurrentAudioName = snapshot.CurrentAudioName,
                IsWifiEnabled = snapshot.IsWifiEnabled,
                IsWifiConnected = snapshot.IsWifiConnected,
                WifiSubtitle = snapshot.WifiSubtitle,
                IsBluetoothEnabled = snapshot.IsBluetoothEnabled,
                BluetoothSubtitle = snapshot.BluetoothSubtitle,
                IsSystemDarkMode = snapshot.IsSystemDarkMode,
                AreDesktopIconsVisible = snapshot.AreDesktopIconsVisible,
            };
        }

        InvalidateVisual();

        var now = DateTime.UtcNow;
        if (!forceWrite && (now - lastDragWriteUtc).TotalMilliseconds < 35) return;
        lastDragWriteUtc = now;

        _ = Task.Run(() =>
        {
            if (type == ControlItemType.Brightness)
                ControlCenterService.Shared.SetBrightness(percent);
            else if (type == ControlItemType.Volume)
                ControlCenterService.Shared.SetMasterVolume(percent);
        });
    }

    private void ToggleVolumeMute()
    {
        var nextMuted = !snapshot.IsMuted;
        snapshot = CloneWith(isMuted: nextMuted);
        InvalidateVisual();
        _ = Task.Run(() => ControlCenterService.Shared.ToggleMasterMute());
        ScheduleDebouncedRefresh();
    }

    private void CycleAudioOutput()
    {
        _ = Task.Run(() =>
        {
            var nextName = ControlCenterService.Shared.CycleNextAudioOutputDevice();
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                snapshot = CloneWith(currentAudioName: nextName);
                InvalidateVisual();
            });
        });
        ScheduleDebouncedRefresh();
    }

    private void ShowAudioOutputMenu()
    {
        var devices = snapshot.AudioDevices;
        if (devices.Count == 0) return;

        var menu = new ContextMenu();
        foreach (var dev in devices)
        {
            var item = new MenuItem
            {
                Header = dev.IsDefault ? $"✓ {dev.ShortName}" : dev.ShortName,
            };
            var id = dev.Id;
            var name = dev.ShortName;
            item.Click += (_, _) =>
            {
                snapshot = CloneWith(currentAudioName: name);
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.SetDefaultAudioOutputDevice(id));
                ScheduleDebouncedRefresh();
            };
            menu.Items.Add(item);
        }
        menu.Open(this);
    }

    private void TriggerToggle(ControlItemType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        switch (type)
        {
            case ControlItemType.WiFi:
            {
                var next = !snapshot.IsWifiEnabled;
                snapshot = CloneWith(isWifiEnabled: next, wifiSubtitle: next ? (isZh ? "已开启" : "On") : (isZh ? "已关闭" : "Off"));
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.ToggleWifiAsync());
                ScheduleDebouncedRefresh();
                break;
            }
            case ControlItemType.Bluetooth:
            {
                var next = !snapshot.IsBluetoothEnabled;
                snapshot = CloneWith(isBluetoothEnabled: next, bluetoothSubtitle: next ? (isZh ? "已开启" : "On") : (isZh ? "已关闭" : "Off"));
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.ToggleBluetoothAsync());
                ScheduleDebouncedRefresh();
                break;
            }
            case ControlItemType.DarkMode:
            {
                var next = !snapshot.IsSystemDarkMode;
                snapshot = CloneWith(isSystemDarkMode: next);
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.ToggleSystemDarkMode());
                ScheduleDebouncedRefresh();
                break;
            }
            case ControlItemType.DesktopIcons:
            {
                var next = !snapshot.AreDesktopIconsVisible;
                snapshot = CloneWith(areDesktopIconsVisible: next);
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.ToggleDesktopIcons());
                ScheduleDebouncedRefresh();
                break;
            }
            case ControlItemType.Microphone:
            {
                var nextMuted = !snapshot.IsMicMuted;
                snapshot = CloneWith(isMicMuted: nextMuted);
                InvalidateVisual();
                _ = Task.Run(() => ControlCenterService.Shared.ToggleMicMute());
                ScheduleDebouncedRefresh();
                break;
            }
        }
    }

    private ControlSnapshot CloneWith(
        bool? isMuted = null,
        bool? isMicMuted = null,
        string? currentAudioName = null,
        bool? isWifiEnabled = null,
        string? wifiSubtitle = null,
        bool? isBluetoothEnabled = null,
        string? bluetoothSubtitle = null,
        bool? isSystemDarkMode = null,
        bool? areDesktopIconsVisible = null) => new()
    {
        Brightness = snapshot.Brightness,
        BrightnessSupported = snapshot.BrightnessSupported,
        Volume = snapshot.Volume,
        IsMuted = isMuted ?? snapshot.IsMuted,
        MicVolume = snapshot.MicVolume,
        IsMicMuted = isMicMuted ?? snapshot.IsMicMuted,
        HasMicrophone = snapshot.HasMicrophone,
        AudioDevices = snapshot.AudioDevices,
        CurrentAudioName = currentAudioName ?? snapshot.CurrentAudioName,
        IsWifiEnabled = isWifiEnabled ?? snapshot.IsWifiEnabled,
        IsWifiConnected = snapshot.IsWifiConnected,
        WifiSubtitle = wifiSubtitle ?? snapshot.WifiSubtitle,
        IsBluetoothEnabled = isBluetoothEnabled ?? snapshot.IsBluetoothEnabled,
        BluetoothSubtitle = bluetoothSubtitle ?? snapshot.BluetoothSubtitle,
        IsSystemDarkMode = isSystemDarkMode ?? snapshot.IsSystemDarkMode,
        AreDesktopIconsVisible = areDesktopIconsVisible ?? snapshot.AreDesktopIconsVisible,
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        hitZones.Clear();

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

        var (gridCols, gridRows) = size switch
        {
            DiscreteSize.Small2x2 => (2, 2),
            DiscreteSize.Medium4x2 => (4, 2),
            _ => (4, 4),
        };

        var pad = size == DiscreteSize.Large4x4 ? 12.0 : 10.0;
        var gap = size == DiscreteSize.Large4x4 ? 10.0 : 8.0;
        var content = new Rect(pad, pad, Math.Max(1, w - pad * 2), Math.Max(1, h - pad * 2));
        var cellW = (content.Width - gap * (gridCols - 1)) / gridCols;
        var cellH = (content.Height - gap * (gridRows - 1)) / gridRows;

        // Concentric corner radius: innerRadius = outerRadius - pad (Apple HIG concentric rounding)
        var outerRadius = WidgetHelper.ResolveCardCornerRadius(this, fallback: 28.0);
        var baseInnerRadius = Math.Clamp(outerRadius - pad, 12.0, Math.Min(cellW, cellH) * 0.48);
        var iconScale = Math.Clamp(model.IconScalePercent, 70, 140) / 100.0;

        var tiles = model.GetLayoutForGrid(gridCols, gridRows);
        foreach (var tile in tiles)
        {
            var rect = new Rect(
                content.X + tile.Column * (cellW + gap),
                content.Y + tile.Row * (cellH + gap),
                tile.ColumnSpan * cellW + (tile.ColumnSpan - 1) * gap,
                tile.RowSpan * cellH + (tile.RowSpan - 1) * gap);

            var tileRadius = Math.Min(baseInnerRadius, Math.Min(rect.Width, rect.Height) * 0.48);
            RenderPlacedTile(context, rect, tile.Type, tile.Shape, tileRadius, iconScale, mode, fgColor);
        }
    }

    private void RenderPlacedTile(
        DrawingContext ctx,
        Rect rect,
        ControlItemType type,
        ControlTileShape shape,
        double radius,
        double iconScale,
        VisualMode mode,
        Color fgColor)
    {
        if (type is ControlItemType.Brightness or ControlItemType.Volume)
        {
            var val = type == ControlItemType.Brightness ? snapshot.Brightness : snapshot.Volume;
            var muted = type == ControlItemType.Volume && snapshot.IsMuted;

            if (rect.Width > rect.Height * 1.15)
            {
                DrawHorizontalSlider(ctx, rect, type, shape, val, muted, radius, iconScale, mode, fgColor, model.ShowSliderPercent);
            }
            else
            {
                DrawVerticalSlider(ctx, rect, type, shape, val, muted, radius, iconScale, mode, fgColor, model.ShowSliderPercent);
            }
            return;
        }

        if (type == ControlItemType.AudioOutput)
        {
            if (rect.Width > rect.Height * 1.2)
                DrawAudioOutputPill(ctx, rect, shape, radius, iconScale, mode, fgColor);
            else
                DrawCompactAudioOutputTile(ctx, rect, shape, radius, iconScale, mode, fgColor);
            return;
        }

        if (rect.Width > rect.Height * 1.25)
            DrawWideTogglePill(ctx, rect, type, shape, radius, iconScale, mode, fgColor);
        else
            DrawCompactToggleTile(ctx, rect, type, shape, radius, iconScale, mode, fgColor);
    }

    private static Rect ResolveShapeRect(Rect rect, ControlTileShape shape, out double shapeRadius, out bool isPureCircle, double baseRadius)
    {
        var minDim = Math.Min(rect.Width, rect.Height);
        var isSquareLike = Math.Abs(rect.Width - rect.Height) <= 18.0;

        if (shape == ControlTileShape.Capsule)
        {
            if (isSquareLike && minDim <= 130.0)
            {
                var dia = minDim * 0.94;
                shapeRadius = dia * 0.5;
                isPureCircle = true;
                return new Rect(rect.Center.X - dia * 0.5, rect.Center.Y - dia * 0.5, dia, dia);
            }

            // Elongated bar (2x1, 1x2, 4x1) -> full continuous capsule; large 2x2 -> deep graceful squircle
            isPureCircle = false;
            shapeRadius = isSquareLike ? minDim * 0.28 : minDim * 0.5;
            return rect;
        }

        // Apple continuous-curvature squircle
        isPureCircle = false;
        shapeRadius = Math.Clamp(baseRadius, minDim * 0.22, minDim * 0.34);
        return rect;
    }

    private static Geometry BuildModuleGeometry(Rect rect, double radius, bool isPureCircle)
    {
        if (isPureCircle)
            return new EllipseGeometry(rect);
        return WidgetHelper.CreateContinuousSquircle(rect, radius, smoothing: 0.62);
    }

    private static void DrawGlassModule(DrawingContext ctx, Rect rect, double radius, bool isPureCircle, Color fill, Color fgColor, bool activeAccent)
    {
        var fillGeo = BuildModuleGeometry(rect, radius, isPureCircle);
        ctx.DrawGeometry(new SolidColorBrush(fill), null, fillGeo);

        var rimAlpha = activeAccent ? 0.22 : 0.14;
        var rimPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, rimAlpha)), 0.75);
        var rimGeo = BuildModuleGeometry(rect.Deflate(0.375), Math.Max(1.0, radius - 0.375), isPureCircle);
        ctx.DrawGeometry(null, rimPen, rimGeo);
    }

    private void DrawCompactToggleTile(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var active = IsToggleActive(type);
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, type, HitKind.Toggle));

        var minDim = Math.Min(rect.Width, rect.Height);
        var showLabel = model.ShowLabels && rect.Height >= 54;
        var btnRect = ResolveShapeRect(rect, shape, out var btnRadius, out var isPureCircle, radius);

        var fill = ResolveCompactTileFill(type, active, isHovered, mode, fgColor);
        DrawGlassModule(ctx, btnRect, btnRadius, isPureCircle, fill, fgColor, active);

        var glyphBrush = ResolveCompactTileGlyphBrush(type, active, mode, fgColor);
        var iconSize = showLabel
            ? Math.Clamp(minDim * 0.33 * iconScale, 16, 32)
            : Math.Clamp(minDim * 0.40 * iconScale, 19, 40);
        var iconY = showLabel ? btnRect.Y + btnRect.Height * 0.39 : btnRect.Center.Y;
        DrawControlIcon(ctx, type, new Point(btnRect.Center.X, iconY), iconSize, glyphBrush, active);

        if (showLabel)
        {
            var fontSize = Math.Clamp(minDim * 0.15, 10.5, 13.0);
            var lbl = new FormattedText(
                GetShortLabel(type),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                fontSize,
                glyphBrush)
            {
                MaxTextWidth = Math.Max(28, btnRect.Width - 12),
                MaxTextHeight = fontSize + 5,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(lbl, new Point(btnRect.X + (btnRect.Width - lbl.Width) * 0.5, btnRect.Bottom - lbl.Height - Math.Max(6, btnRect.Height * 0.095)));
        }
    }

    private void DrawCompactAudioOutputTile(
        DrawingContext ctx, Rect rect, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, ControlItemType.AudioOutput, HitKind.AudioOutput));

        var minDim = Math.Min(rect.Width, rect.Height);
        var showLabel = model.ShowLabels && rect.Height >= 54;
        var btnRect = ResolveShapeRect(rect, shape, out var btnRadius, out var isPureCircle, radius);

        var fill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, btnRect, btnRadius, isPureCircle, fill, fgColor, false);

        IBrush glyphBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.92));
        var iconSize = showLabel
            ? Math.Clamp(minDim * 0.33 * iconScale, 16, 32)
            : Math.Clamp(minDim * 0.40 * iconScale, 19, 40);
        var iconY = showLabel ? btnRect.Y + btnRect.Height * 0.39 : btnRect.Center.Y;
        DrawControlIcon(ctx, ControlItemType.AudioOutput, new Point(btnRect.Center.X, iconY), iconSize, glyphBrush, true);

        if (showLabel)
        {
            var fontSize = Math.Clamp(minDim * 0.145, 10.5, 13.0);
            var lbl = new FormattedText(
                snapshot.CurrentAudioName,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                fontSize,
                glyphBrush)
            {
                MaxTextWidth = Math.Max(28, btnRect.Width - 12),
                MaxTextHeight = fontSize + 5,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(lbl, new Point(btnRect.X + (btnRect.Width - lbl.Width) * 0.5, btnRect.Bottom - lbl.Height - Math.Max(6, btnRect.Height * 0.095)));
        }
    }

    private void DrawWideTogglePill(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var active = IsToggleActive(type);
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, type, HitKind.Toggle));

        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var cy = modRect.Center.Y;
        var badgeDia = Math.Clamp(modRect.Height * 0.62, 28, 42);
        var badgeFill = ResolveCompactTileFill(type, active, hovered: false, mode, fgColor);
        var badgeGlyph = ResolveCompactTileGlyphBrush(type, active, mode, fgColor);
        var iconSize = Math.Clamp(badgeDia * 0.54 * iconScale, 15, 24);

        if (!model.ShowLabels)
        {
            var centerBadge = new Point(modRect.Center.X, cy);
            ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, centerBadge, badgeDia * 0.5, badgeDia * 0.5);
            DrawControlIcon(ctx, type, centerBadge, iconSize, badgeGlyph, active);
            return;
        }

        var leadPad = shape == ControlTileShape.Capsule
            ? Math.Max(10, (modRect.Height - badgeDia) * 0.5)
            : Math.Max(12, modRect.Height * 0.18);
        var badgeCenter = new Point(modRect.X + leadPad + badgeDia * 0.5, cy);
        ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, badgeCenter, badgeDia * 0.5, badgeDia * 0.5);
        DrawControlIcon(ctx, type, badgeCenter, iconSize, badgeGlyph, active);

        var titleSize = Math.Clamp(modRect.Height * 0.21, 12.0, 14.5);
        var subSize = Math.Clamp(modRect.Height * 0.165, 10.5, 12.5);
        var textX = badgeCenter.X + badgeDia * 0.5 + 10;
        var maxW = Math.Max(36, modRect.Right - textX - 14);

        IBrush titleBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.95));
        IBrush subBrush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62));

        var title = new FormattedText(
            GetShortLabel(type),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            titleSize,
            titleBrush)
        {
            MaxTextWidth = maxW,
            MaxTextHeight = titleSize + 5,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new FormattedText(
            GetSubtitle(type),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
            subSize,
            subBrush)
        {
            MaxTextWidth = maxW,
            MaxTextHeight = subSize + 4,
            Trimming = TextTrimming.CharacterEllipsis,
        };

        var stackH = title.Height + sub.Height + 1;
        ctx.DrawText(title, new Point(textX, cy - stackH * 0.5));
        ctx.DrawText(sub, new Point(textX, cy - stackH * 0.5 + title.Height + 1));
    }

    private void DrawAudioOutputPill(
        DrawingContext ctx, Rect rect, ControlTileShape shape, double radius, double iconScale, VisualMode mode, Color fgColor)
    {
        var isHovered = hoveredZone?.Bounds == rect;
        hitZones.Add(new HitZone(rect, ControlItemType.AudioOutput, HitKind.AudioOutput));

        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var cy = modRect.Center.Y;
        var badgeDia = Math.Clamp(modRect.Height * 0.60, 26, 40);
        var leadPad = shape == ControlTileShape.Capsule
            ? Math.Max(10, (modRect.Height - badgeDia) * 0.5)
            : Math.Max(12, modRect.Height * 0.18);
        var badgeCenter = new Point(modRect.X + leadPad + badgeDia * 0.5, cy);
        var badgeFill = mode == VisualMode.FullColor
            ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)
            : WidgetHelper.WithAlpha(fgColor, 0.14);
        ctx.DrawEllipse(new SolidColorBrush(badgeFill), null, badgeCenter, badgeDia * 0.5, badgeDia * 0.5);

        IBrush brush = new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.94));
        var iconSize = Math.Clamp(badgeDia * 0.54 * iconScale, 15, 24);
        DrawControlIcon(ctx, ControlItemType.AudioOutput, badgeCenter, iconSize, brush, true);

        var fontSize = Math.Clamp(modRect.Height * 0.205, 12.0, 14.0);
        var textX = badgeCenter.X + badgeDia * 0.5 + 10;
        var nameFt = new FormattedText(
            snapshot.CurrentAudioName,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            fontSize,
            brush)
        {
            MaxTextWidth = Math.Max(40, modRect.Right - textX - 24),
            MaxTextHeight = fontSize + 6,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        ctx.DrawText(nameFt, new Point(textX, cy - nameFt.Height * 0.5));

        var chevPen = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.52)), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var cx = modRect.Right - 16;
        ctx.DrawLine(chevPen, new Point(cx - 3.0, cy - 4.0), new Point(cx + 2.0, cy));
        ctx.DrawLine(chevPen, new Point(cx + 2.0, cy), new Point(cx - 3.0, cy + 4.0));
    }

    private void DrawHorizontalSlider(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double value, bool muted,
        double radius, double iconScale, VisualMode mode, Color fgColor, bool showPercent)
    {
        var isHovered = hoveredZone?.ItemType == type;
        var pct = muted ? 0.0 : Math.Clamp(value, 0.0, 100.0);

        // Capsule mode: full-height pill slider aligned pixel-for-pixel with adjacent tiles, flat progress edge
        if (shape == ControlTileShape.Capsule)
        {
            var barRect = rect;
            var barH = barRect.Height;
            var barR = barH * 0.5;

            var leadZone = new Rect(barRect.X, barRect.Y, Math.Min(barH, barRect.Width * 0.4), barH);
            hitZones.Add(new HitZone(barRect, type, HitKind.Slider, IsVerticalSlider: false, LeadingIconRect: leadZone));

            var troughColor = mode == VisualMode.FullColor
                ? Color.FromArgb(isHovered ? (byte)0x48 : (byte)0x38, 0x00, 0x00, 0x00)
                : WidgetHelper.WithAlpha(fgColor, isHovered ? 0.20 : 0.14);
            DrawGlassModule(ctx, barRect, barR, isPureCircle: false, troughColor, fgColor, false);

            var fillW = pct <= 0 ? 0.0 : Math.Clamp(barRect.Width * (pct / 100.0), 0.0, barRect.Width);
            if (fillW > 0.5)
            {
                var fillColor = mode switch
                {
                    VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.90),
                    VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.88)),
                    _ => Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
                };
                var clipGeo = BuildModuleGeometry(barRect, barR, isPureCircle: false);
                using (ctx.PushGeometryClip(clipGeo))
                {
                    ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new Rect(barRect.X, barRect.Y, fillW, barH));
                }
            }

            var iconCenter = new Point(barRect.X + barR * 0.92, barRect.Center.Y);
            var iconSize = Math.Clamp(barH * 0.40 * iconScale, 16.0, 24.0);
            var iconOnFill = fillW >= (iconCenter.X - barRect.X) + iconSize * 0.15;
            var iconColor = iconOnFill ? Color.Parse("#2C2C2E") : WidgetHelper.WithAlpha(fgColor, 0.90);
            DrawControlIcon(ctx, type, iconCenter, iconSize, new SolidColorBrush(iconColor), !muted, value);

            if (showPercent && barRect.Width >= 100)
            {
                var pctFt = new FormattedText(
                    $"{(int)Math.Round(pct)}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                    Math.Clamp(barH * 0.24, 11.0, 13.5),
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.78)));
                var pctX = barRect.Right - pctFt.Width - Math.Clamp(barR * 0.58, 12.0, 20.0);
                var pctOnFill = fillW >= (pctX - barRect.X) + pctFt.Width * 0.45;
                if (pctOnFill)
                {
                    pctFt = new FormattedText(
                        $"{(int)Math.Round(pct)}%",
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                        Math.Clamp(barH * 0.24, 11.0, 13.5),
                        new SolidColorBrush(Color.Parse("#2C2C2E")));
                }
                ctx.DrawText(pctFt, new Point(pctX, barRect.Center.Y - pctFt.Height * 0.5));
            }
            return;
        }

        // Squircle mode: graceful continuous-curvature card with header + nested flat-end slider
        var hasHeader = rect.Height >= 56.0;
        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var surfaceFill = ResolveModuleSurfaceFill(isHovered, mode, fgColor);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, surfaceFill, fgColor, false);

        var padX = Math.Clamp(modRect.Height * 0.16, 10.0, 14.0);
        var trackH = hasHeader
            ? Math.Clamp(modRect.Height * 0.36, 22.0, 28.0)
            : Math.Clamp(modRect.Height * 0.62, 22.0, 30.0);
        var trackY = hasHeader
            ? modRect.Bottom - padX * 0.85 - trackH
            : modRect.Center.Y - trackH * 0.5;
        var trackRect = new Rect(modRect.X + padX, trackY, Math.Max(36, modRect.Width - padX * 2), trackH);
        var trackR = trackH * 0.5;

        if (hasHeader)
        {
            var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
            var titleText = type == ControlItemType.Brightness
                ? (isZh ? "显示器" : "Display")
                : (isZh ? "声音" : "Sound");
            var hdrFt = new FormattedText(
                titleText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                Math.Clamp(modRect.Height * 0.165, 11.0, 13.0),
                new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.90)));
            var hdrY = modRect.Y + Math.Max(7.0, (trackRect.Y - modRect.Y - hdrFt.Height) * 0.52);
            ctx.DrawText(hdrFt, new Point(trackRect.X + 1.0, hdrY));

            if (showPercent)
            {
                var pctFt = new FormattedText(
                    $"{(int)Math.Round(pct)}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                    Math.Clamp(modRect.Height * 0.155, 10.5, 12.5),
                    new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.62)));
                ctx.DrawText(pctFt, new Point(trackRect.Right - pctFt.Width - 1.0, hdrY + (hdrFt.Height - pctFt.Height) * 0.5));
            }
        }

        var hitB = new Rect(trackRect.X, modRect.Y, trackRect.Width, modRect.Height);
        var leadZ = new Rect(trackRect.X, trackRect.Y - 4, trackH + 6, trackH + 8);
        hitZones.Add(new HitZone(hitB, type, HitKind.Slider, IsVerticalSlider: false, LeadingIconRect: leadZ));

        var troughCol = mode == VisualMode.FullColor
            ? Color.FromArgb(0x3C, 0x00, 0x00, 0x00)
            : WidgetHelper.WithAlpha(fgColor, 0.16);
        var troughRim = new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.16)), 0.75);
        ctx.DrawRectangle(new SolidColorBrush(troughCol), troughRim, new RoundedRect(trackRect, trackR));

        var fw = pct <= 0 ? 0.0 : Math.Clamp(trackRect.Width * (pct / 100.0), 0.0, trackRect.Width);
        if (fw > 0.5)
        {
            var fc = mode switch
            {
                VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.90),
                VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.88)),
                _ => Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
            };
            using (ctx.PushClip(new RoundedRect(trackRect, trackR)))
            {
                ctx.DrawRectangle(new SolidColorBrush(fc), null, new Rect(trackRect.X, trackRect.Y, fw, trackH));
            }
        }

        var ic = new Point(trackRect.X + trackR, trackRect.Center.Y);
        var iSize = Math.Clamp(trackH * 0.58 * iconScale, 13.0, 18.0);
        var onFill = fw >= trackR + iSize * 0.15;
        var col = onFill ? Color.Parse("#2C2C2E") : WidgetHelper.WithAlpha(fgColor, 0.86);
        DrawControlIcon(ctx, type, ic, iSize, new SolidColorBrush(col), !muted, value);
    }

    private void DrawVerticalSlider(
        DrawingContext ctx, Rect rect, ControlItemType type, ControlTileShape shape, double value, bool muted,
        double radius, double iconScale, VisualMode mode, Color fgColor, bool showPercent)
    {
        var modRect = ResolveShapeRect(rect, shape, out var modRadius, out var isPureCircle, radius);
        var leadZone = new Rect(modRect.X, modRect.Bottom - Math.Min(modRect.Width, modRect.Height * 0.36), modRect.Width, Math.Min(modRect.Width, modRect.Height * 0.36));
        hitZones.Add(new HitZone(modRect, type, HitKind.Slider, IsVerticalSlider: true, LeadingIconRect: leadZone));

        var trackColor = mode == VisualMode.FullColor
            ? Color.FromArgb(0x38, 0x00, 0x00, 0x00)
            : WidgetHelper.WithAlpha(fgColor, 0.14);
        DrawGlassModule(ctx, modRect, modRadius, isPureCircle, trackColor, fgColor, false);

        var pct = muted ? 0.0 : Math.Clamp(value, 0.0, 100.0);
        var fillH = pct <= 0 ? 0.0 : modRect.Height * (pct / 100.0);
        fillH = Math.Min(fillH, modRect.Height);

        if (fillH > 1)
        {
            var fillColor = mode switch
            {
                VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, 0.88),
                VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, WidgetHelper.WithAlpha(fgColor, 0.86)),
                _ => Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF),
            };
            var clipGeo = BuildModuleGeometry(modRect, modRadius, isPureCircle);
            using (ctx.PushGeometryClip(clipGeo))
            {
                ctx.DrawRectangle(new SolidColorBrush(fillColor), null, new Rect(modRect.X, modRect.Bottom - fillH, modRect.Width, fillH));
            }
        }

        var isTall = modRect.Height > modRect.Width * 1.15;
        var minDim = Math.Min(modRect.Width, modRect.Height);
        var iconY = isTall ? modRect.Bottom - Math.Min(modRect.Width * 0.48, 28.0) : modRect.Center.Y;
        var iconOnFill = (modRect.Bottom - iconY) <= fillH - 4.0;
        var iconColor = iconOnFill
            ? Color.Parse("#2C2C2E")
            : WidgetHelper.WithAlpha(fgColor, 0.90);
        var iconSize = Math.Clamp(minDim * 0.38 * iconScale, 16, 32);
        DrawControlIcon(ctx, type, new Point(modRect.Center.X, iconY), iconSize, new SolidColorBrush(iconColor), !muted, value);

        if (showPercent && isTall)
        {
            var fontSize = Math.Clamp(modRect.Width * 0.18, 11.0, 13.5);
            var pctColor = fillH >= modRect.Height - 28
                ? Color.Parse("#2C2C2E")
                : WidgetHelper.WithAlpha(fgColor, 0.82);
            var ft = new FormattedText(
                $"{(int)Math.Round(pct)}%",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                fontSize,
                new SolidColorBrush(pctColor));
            ctx.DrawText(ft, new Point(modRect.X + (modRect.Width - ft.Width) * 0.5, modRect.Y + 10));
        }
    }

    private Color ResolveModuleSurfaceFill(bool hovered, VisualMode mode, Color fgColor)
    {
        return mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.WithAlpha(fgColor, hovered ? 0.16 : 0.10),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Fill, WidgetHelper.WithAlpha(fgColor, 0.12)),
            _ => Color.FromArgb(hovered ? (byte)0x2C : (byte)0x1E, 0xFF, 0xFF, 0xFF),
        };
    }

    private Color ResolveCompactTileFill(ControlItemType type, bool active, bool hovered, VisualMode mode, Color fgColor)
    {
        if (!active)
            return ResolveModuleSurfaceFill(hovered, mode, fgColor);

        if (mode == VisualMode.ClearDimmed)
            return WidgetHelper.WithAlpha(fgColor, hovered ? 0.94 : 0.88);

        if (mode == VisualMode.Tinted)
            return WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Accent, fgColor);

        return type switch
        {
            ControlItemType.WiFi => Color.Parse("#0A84FF"),
            ControlItemType.Bluetooth => Color.Parse("#0A84FF"),
            ControlItemType.DarkMode => Color.Parse("#5E5CE6"),
            ControlItemType.DesktopIcons => Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF),
            ControlItemType.Microphone => snapshot.IsMicMuted ? Color.Parse("#FF453A") : Color.Parse("#FF9F0A"),
            _ => Color.Parse("#0A84FF"),
        };
    }

    private IBrush ResolveCompactTileGlyphBrush(ControlItemType type, bool active, VisualMode mode, Color fgColor)
    {
        if (!active) return new SolidColorBrush(WidgetHelper.WithAlpha(fgColor, 0.88));
        if (mode == VisualMode.ClearDimmed) return Brushes.Black;
        if (mode == VisualMode.Tinted)
            return new SolidColorBrush(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.OnAccent, Colors.Black));
        if (type == ControlItemType.DesktopIcons)
            return new SolidColorBrush(Color.Parse("#1C1C1E"));
        return Brushes.White;
    }

    private bool IsToggleActive(ControlItemType type) => type switch
    {
        ControlItemType.WiFi => snapshot.IsWifiEnabled,
        ControlItemType.Bluetooth => snapshot.IsBluetoothEnabled,
        ControlItemType.DarkMode => snapshot.IsSystemDarkMode,
        ControlItemType.DesktopIcons => snapshot.AreDesktopIconsVisible,
        ControlItemType.Microphone => !snapshot.IsMicMuted,
        _ => false,
    };

    private static string GetShortLabel(ControlItemType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return type switch
        {
            ControlItemType.Brightness => isZh ? "显示亮度" : "Display",
            ControlItemType.Volume => isZh ? "声音" : "Sound",
            ControlItemType.AudioOutput => isZh ? "音频输出" : "Audio Output",
            ControlItemType.Microphone => isZh ? "麦克风" : "Mic",
            ControlItemType.WiFi => "Wi-Fi",
            ControlItemType.Bluetooth => isZh ? "蓝牙" : "Bluetooth",
            ControlItemType.DarkMode => isZh ? "深色模式" : "Dark Mode",
            ControlItemType.DesktopIcons => isZh ? "桌面图标" : "Icons",
            _ => type.ToString(),
        };
    }

    private string GetSubtitle(ControlItemType type)
    {
        var isZh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        return type switch
        {
            ControlItemType.WiFi => snapshot.WifiSubtitle,
            ControlItemType.Bluetooth => snapshot.BluetoothSubtitle,
            ControlItemType.Microphone => snapshot.IsMicMuted ? (isZh ? "已静音" : "Muted") : (isZh ? "收音中" : "Live"),
            ControlItemType.DarkMode => snapshot.IsSystemDarkMode ? (isZh ? "深色" : "Dark") : (isZh ? "浅色" : "Light"),
            ControlItemType.DesktopIcons => snapshot.AreDesktopIconsVisible ? (isZh ? "显示" : "Visible") : (isZh ? "隐藏" : "Hidden"),
            _ => string.Empty,
        };
    }

    private static void DrawControlIcon(
        DrawingContext ctx, ControlItemType type, Point c, double size,
        IBrush brush, bool active, double level = 75)
    {
        var stroke = Math.Max(1.4, size * 0.075);
        var pen = new Pen(brush, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var s = size / 24.0;
        Point P(double x, double y) => new(c.X + (x - 12.0) * s, c.Y + (y - 12.0) * s);

        switch (type)
        {
            case ControlItemType.WiFi:
            {
                ctx.DrawEllipse(brush, null, P(12, 18.2), 1.3 * s, 1.3 * s);
                double[] radii = [4.4, 8.0, 11.4];
                foreach (var rr in radii)
                {
                    var rad = rr * s;
                    var start = new Point(P(12, 18.2).X - rad * 0.707, P(12, 18.2).Y - rad * 0.707);
                    var end = new Point(P(12, 18.2).X + rad * 0.707, P(12, 18.2).Y - rad * 0.707);
                    var arc = new StreamGeometry();
                    using (var gc = arc.Open())
                    {
                        gc.BeginFigure(start, false);
                        gc.ArcTo(end, new Size(rad, rad), 0, false, SweepDirection.Clockwise);
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, arc);
                }
                if (!active)
                    ctx.DrawLine(pen, P(4, 4), P(20, 20));
                break;
            }
            case ControlItemType.Bluetooth:
            {
                var g = new StreamGeometry();
                using (var gc = g.Open())
                {
                    gc.BeginFigure(P(7.5, 7.8), false);
                    gc.LineTo(P(16.5, 16.0));
                    gc.LineTo(P(12.0, 20.2));
                    gc.LineTo(P(12.0, 3.8));
                    gc.LineTo(P(16.5, 8.0));
                    gc.LineTo(P(7.5, 16.2));
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, g);
                break;
            }
            case ControlItemType.Brightness:
            {
                ctx.DrawEllipse(null, pen, P(12, 12), 4.0 * s, 4.0 * s);
                for (var i = 0; i < 8; i++)
                {
                    var ang = i * Math.PI / 4.0;
                    var cos = Math.Cos(ang);
                    var sin = Math.Sin(ang);
                    ctx.DrawLine(pen,
                        new Point(c.X + cos * 6.8 * s, c.Y + sin * 6.8 * s),
                        new Point(c.X + cos * 9.5 * s, c.Y + sin * 9.5 * s));
                }
                break;
            }
            case ControlItemType.Volume:
            {
                var spk = new StreamGeometry();
                using (var gc = spk.Open())
                {
                    gc.BeginFigure(P(4.2, 9.5), true);
                    gc.LineTo(P(8.0, 9.5));
                    gc.LineTo(P(12.6, 5.8));
                    gc.LineTo(P(12.6, 18.2));
                    gc.LineTo(P(8.0, 14.5));
                    gc.LineTo(P(4.2, 14.5));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(brush, pen, spk);

                if (!active || level <= 0.5)
                {
                    ctx.DrawLine(pen, P(16.0, 9.6), P(20.2, 14.4));
                    ctx.DrawLine(pen, P(20.2, 9.6), P(16.0, 14.4));
                }
                else
                {
                    DrawSoundWave(ctx, P(13.2, 12.0), 3.2 * s, pen);
                    if (level >= 45)
                        DrawSoundWave(ctx, P(13.2, 12.0), 6.2 * s, pen);
                }
                break;
            }
            case ControlItemType.AudioOutput:
            {
                var r = 6.8 * s;
                var arch = new StreamGeometry();
                using (var gc = arch.Open())
                {
                    gc.BeginFigure(new Point(c.X - r, c.Y + 1.0 * s), false);
                    gc.ArcTo(new Point(c.X + r, c.Y + 1.0 * s), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, arch);
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X - r - 1.2 * s, c.Y + 0.5 * s, 3.2 * s, 6.2 * s), 1.4 * s));
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(c.X + r - 2.0 * s, c.Y + 0.5 * s, 3.2 * s, 6.2 * s), 1.4 * s));
                break;
            }
            case ControlItemType.Microphone:
            {
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(P(9.0, 3.6).X, P(9.0, 3.6).Y, 6.0 * s, 10.0 * s), 3.0 * s));
                var cradle = new StreamGeometry();
                using (var gc = cradle.Open())
                {
                    gc.BeginFigure(P(6.6, 11.4), false);
                    gc.ArcTo(P(17.4, 11.4), new Size(5.4 * s, 5.4 * s), 0, false, SweepDirection.CounterClockwise);
                    gc.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, cradle);
                ctx.DrawLine(pen, P(12.0, 16.8), P(12.0, 20.2));
                ctx.DrawLine(pen, P(8.6, 20.2), P(15.4, 20.2));
                if (!active)
                    ctx.DrawLine(pen, P(4.2, 4.2), P(19.8, 19.8));
                break;
            }
            case ControlItemType.DarkMode:
            {
                ctx.DrawEllipse(null, pen, P(12, 12), 7.8 * s, 7.8 * s);
                var half = new StreamGeometry();
                using (var gc = half.Open())
                {
                    gc.BeginFigure(P(12, 4.2), true);
                    gc.ArcTo(P(12, 19.8), new Size(7.8 * s, 7.8 * s), 0, false, active ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(brush, null, half);
                break;
            }
            case ControlItemType.DesktopIcons:
            {
                ctx.DrawRectangle(null, pen, new RoundedRect(new Rect(P(3.4, 4.6).X, P(3.4, 4.6).Y, 17.2 * s, 11.8 * s), 2.0 * s));
                ctx.DrawLine(pen, P(12.0, 16.4), P(12.0, 19.6));
                ctx.DrawLine(pen, P(8.0, 19.6), P(16.0, 19.6));
                if (active)
                {
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(6.6, 7.2).X, P(6.6, 7.2).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(10.6, 7.2).X, P(10.6, 7.2).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(6.6, 11.0).X, P(6.6, 11.0).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                    ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(P(10.6, 11.0).X, P(10.6, 11.0).Y, 2.2 * s, 2.2 * s), 0.5 * s));
                }
                else
                {
                    ctx.DrawLine(pen, P(4.2, 4.2), P(19.8, 19.8));
                }
                break;
            }
        }
    }

    private static void DrawSoundWave(DrawingContext ctx, Point origin, double radius, Pen pen)
    {
        var start = new Point(origin.X + radius * 0.707, origin.Y - radius * 0.707);
        var end = new Point(origin.X + radius * 0.707, origin.Y + radius * 0.707);
        var arc = new StreamGeometry();
        using (var gc = arc.Open())
        {
            gc.BeginFigure(start, false);
            gc.ArcTo(end, new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            gc.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, arc);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
    }
}
