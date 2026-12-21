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

public sealed partial class ControlCenterView : FixedWidgetBase<ControlCenterModel>
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    public override bool UsesGlassFrameInColorful => true;

    private enum HitKind { Toggle, Slider, AudioOutput }

    private sealed record HitZone(
        Rect Bounds,
        ControlItemType ItemType,
        HitKind Kind,
        bool IsVerticalSlider = false,
        Rect LeadingIconRect = default);

    private ControlCenterModel model => Model;
    private bool disposed => IsDisposed;

    private ControlSnapshot snapshot;
    private readonly List<HitZone> hitZones = new(12);
    private HitZone? hoveredZone;
    private HitZone? draggingSlider;
    private DateTime suppressPollUntilUtc = DateTime.MinValue;
    private DateTime lastDragWriteUtc = DateTime.MinValue;

    public ControlCenterView() : this(new ControlCenterModel(), null) { }

    public ControlCenterView(ControlCenterModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        snapshot = IsPreviewMode ? ControlSnapshot.CreatePreview() : ControlSnapshot.CreateEmpty();
        RegisterTimer(TimeSpan.FromMilliseconds(1800), () => RefreshSnapshot(forceSlowQueries: false));
    }

    protected override void OnAttached() => RefreshSnapshot(forceSlowQueries: true);
    protected override void OnResume() => RefreshSnapshot(forceSlowQueries: true);
    protected override void OnActiveStateChanged(bool isActive)
    {
        if (isActive) RefreshSnapshot(forceSlowQueries: false);
    }

    protected override void OnModelUpdated(ControlCenterModel previous, ControlCenterModel current, WidgetLayout layout)
        => RefreshSnapshot(forceSlowQueries: false);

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
            if (!IsDisposed && IsAttached && !IsSuspended)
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
            if (!snapshot.BrightnessSupported) return;
            var next = Math.Clamp(snapshot.Brightness + delta, 0, 100);
            ApplySliderValue(ControlItemType.Brightness, next, forceWrite: true);
        }
        else if (hit.ItemType == ControlItemType.Volume)
        {
            if (!snapshot.Volume.HasValue) return;
            var next = Math.Clamp(snapshot.Volume.Value + delta, 0, 100);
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

}
