using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed class MapView : FixedWidgetBase<MapModel>, IWidgetActionHandler
{
    public override string? LinkedNativeAppId => "maps";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private MapModel model => Model;
    private bool disposed => IsDisposed;
    private bool isSuspended => IsSuspended;
    private bool renderActive => IsRenderActive;
    private readonly MapTileService tileService = new();
    private readonly CancellationTokenSource lifetime = new();

    private double viewLat;
    private double viewLon;
    private int viewZoom;

    // Runtime location overlay produced by IP geolocation (never written back to the saved model).
    private double? runtimeLat;
    private double? runtimeLon;
    private string? runtimeName;
    private string? runtimeSubtitle;
    private Task<LocationResult>? locateTask;
    private bool autoLocateDone;

    private Rect zoomInRect;
    private Rect zoomOutRect;
    private Rect infoPillRect;

    private bool isDragging;
    private Point dragStartPos;
    private double dragStartWorldX;
    private double dragStartWorldY;
    private bool movedDuringDrag;
    private DateTime lastClickUtc = DateTime.MinValue;

    public MapView() : this(new MapModel(), null) { }

    public MapView(MapModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        viewLat = Model.Latitude;
        viewLon = Model.Longitude;
        viewZoom = Math.Clamp(Model.Zoom, MapModel.MinZoom, MapModel.MaxZoom);

        tileService.TileLoaded += () =>
        {
            if (disposed) return;
            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
        };

        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    protected override void OnAttached()
    {
        TryAutoLocate();
    }

    protected override void OnModelUpdated(MapModel previous, MapModel current, WidgetLayout layout)
    {
        var centerChanged = Math.Abs(previous.Latitude - current.Latitude) > 1e-7
            || Math.Abs(previous.Longitude - current.Longitude) > 1e-7;
        var placeNameChanged = !string.Equals(previous.LocationName ?? "", current.LocationName ?? "", StringComparison.Ordinal)
            || !string.Equals(previous.LocationSubtitle ?? "", current.LocationSubtitle ?? "", StringComparison.Ordinal);

        if (centerChanged || placeNameChanged)
        {
            // The saved place changed (preset / search / settings panel): drop the runtime location overlay.
            runtimeLat = null;
            runtimeLon = null;
            runtimeName = null;
            runtimeSubtitle = null;
            viewLat = current.Latitude;
            viewLon = current.Longitude;
        }
        else if (runtimeLat == null && runtimeLon == null)
        {
            // Keep the existing recenter-on-settings-refresh behavior when no location overlay is active.
            viewLat = current.Latitude;
            viewLon = current.Longitude;
        }

        viewZoom = Math.Clamp(current.Zoom, MapModel.MinZoom, MapModel.MaxZoom);

        if (current.AutoLocate && !previous.AutoLocate)
        {
            autoLocateDone = false;
            if (IsAttached) TryAutoLocate();
        }
    }

    protected override void OnActiveStateChanged(bool isActive)
    {
        if (isActive) InvalidateVisual();
    }

    // ---------------- IP geolocation (runtime overlay + locateNow action) ----------------

    private double EffectiveLat => runtimeLat ?? viewLat;
    private double EffectiveLon => runtimeLon ?? viewLon;
    private string EffectiveName => !string.IsNullOrWhiteSpace(runtimeName) ? runtimeName! : model.LocationName ?? string.Empty;
    private string EffectiveSubtitle => runtimeSubtitle ?? model.LocationSubtitle ?? string.Empty;

    private static string? FirstNonEmpty(string? first, string? second)
    {
        if (!string.IsNullOrWhiteSpace(first)) return first.Trim();
        if (!string.IsNullOrWhiteSpace(second)) return second.Trim();
        return null;
    }

    private void TryAutoLocate()
    {
        if (disposed || autoLocateDone || !model.AutoLocate) return;
        autoLocateDone = true;
        _ = LocateAsync();
    }

    private Task<LocationResult> LocateAsync()
    {
        if (locateTask is { IsCompleted: false } pending)
            return pending;

        var task = LocateCoreAsync();
        locateTask = task;
        return task;
    }

    /// <summary>
    /// Resolves the coarse IP location off the UI thread and applies it as a runtime overlay
    /// (center, name, subtitle). The saved <see cref="MapModel"/> is never modified.
    /// </summary>
    private async Task<LocationResult> LocateCoreAsync()
    {
        try
        {
            var result = await Task.Run(() => GeoLocationService.GetCurrentLocationAsync(lifetime.Token), lifetime.Token);
            if (disposed) return result;

            if (result.Success)
            {
                runtimeLat = result.Latitude;
                runtimeLon = result.Longitude;
                viewLat = result.Latitude;
                viewLon = result.Longitude;
                runtimeName = FirstNonEmpty(result.City, result.FormattedAddress);
                runtimeSubtitle = FirstNonEmpty(result.FormattedAddress, null) ?? string.Empty;
                InvalidateVisual();
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return new LocationResult(false, 0, 0, null, null, "cancelled");
        }
        catch (Exception ex)
        {
            return new LocationResult(false, 0, 0, null, null, ex.Message);
        }
        finally
        {
            locateTask = null;
        }
    }

    public async Task<string?> ExecuteWidgetActionAsync(string action, JsonObject? args)
    {
        if (!string.Equals(action, "locateNow", StringComparison.OrdinalIgnoreCase))
            return null;

        if (disposed)
            return new JsonObject { ["ok"] = false, ["error"] = "disposed" }.ToJsonString();

        var result = await LocateAsync();
        if (disposed) return null;

        return result.Success
            ? new JsonObject
            {
                ["ok"] = true,
                ["city"] = result.City ?? string.Empty,
                ["address"] = result.FormattedAddress ?? string.Empty,
                ["latitude"] = result.Latitude,
                ["longitude"] = result.Longitude,
            }.ToJsonString()
            : new JsonObject
            {
                ["ok"] = false,
                ["error"] = result.ErrorMessage ?? "定位失败",
            }.ToJsonString();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var pos = e.GetPosition(this);
        if (model.ShowControls && zoomInRect.Contains(pos))
        {
            viewZoom = Math.Clamp(viewZoom + 1, MapModel.MinZoom, MapModel.MaxZoom);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (model.ShowControls && zoomOutRect.Contains(pos))
        {
            viewZoom = Math.Clamp(viewZoom - 1, MapModel.MinZoom, MapModel.MaxZoom);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (model.AllowMapDrag)
        {
            isDragging = true;
            movedDuringDrag = false;
            dragStartPos = pos;
            var effectiveProvider = WidgetHelper.ResolveVisualMode(this) == VisualMode.ClearDimmed
                ? "AppleDark"
                : MapTileService.NormalizeProvider(model.Provider);
            var centerLat = EffectiveLat;
            var centerLon = EffectiveLon;
            var (startLat, startLon) = MapTileService.UsesGcj02(effectiveProvider)
                ? MapTileService.Wgs84ToGcj02(centerLat, centerLon)
                : (centerLat, centerLon);
            (dragStartWorldX, dragStartWorldY) = MapTileService.LatLonToWorldPixels(startLat, startLon, viewZoom);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!isDragging) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - dragStartPos.X;
        var dy = pos.Y - dragStartPos.Y;
        if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
            movedDuringDrag = true;

        if (movedDuringDrag)
        {
            var (newLat, newLon) = MapTileService.WorldPixelsToLatLon(dragStartWorldX - dx, dragStartWorldY - dy, viewZoom);
            var effectiveProvider = WidgetHelper.ResolveVisualMode(this) == VisualMode.ClearDimmed
                ? "AppleDark"
                : MapTileService.NormalizeProvider(model.Provider);
            (viewLat, viewLon) = MapTileService.UsesGcj02(effectiveProvider)
                ? MapTileService.Gcj02ToWgs84(newLat, newLon)
                : (newLat, newLon);
            // The viewport no longer sits on the located point; keep only the (recentered) view position.
            runtimeLat = null;
            runtimeLon = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var wasMoved = movedDuringDrag;
        if (isDragging)
        {
            isDragging = false;
            movedDuringDrag = false;
            e.Pointer.Capture(null);
        }

        if (wasMoved) return;

        var pos = e.GetPosition(this);
        var now = DateTime.UtcNow;
        var isDouble = (now - lastClickUtc).TotalMilliseconds <= 360;
        lastClickUtc = now;

        if (isDouble)
        {
            OpenExternalMap();
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!model.AllowMapDrag) return;
        var delta = e.Delta.Y > 0 ? 1 : (e.Delta.Y < 0 ? -1 : 0);
        if (delta != 0)
        {
            viewZoom = Math.Clamp(viewZoom + delta, MapModel.MinZoom, MapModel.MaxZoom);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private void OpenExternalMap()
    {
        try
        {
            var useGcj = MapTileService.UsesGcj02(model.Provider);
            var lat = EffectiveLat;
            var lon = EffectiveLon;
            var (extLat, extLon) = useGcj ? MapTileService.Wgs84ToGcj02(lat, lon) : (lat, lon);
            var latStr = extLat.ToString("F6", CultureInfo.InvariantCulture);
            var lonStr = extLon.ToString("F6", CultureInfo.InvariantCulture);
            var name = Uri.EscapeDataString(string.IsNullOrWhiteSpace(EffectiveName) ? "位置" : EffectiveName.Trim());
            var url = useGcj
                ? $"https://uri.amap.com/marker?position={lonStr},{latStr}&name={name}"
                : $"https://www.openstreetmap.org/?mlat={latStr}&mlon={lonStr}#map={viewZoom}/{latStr}/{lonStr}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 1 || height <= 1) return;

        var rect = new Rect(0, 0, width, height);
        var radius = WidgetHelper.ResolveCardCornerRadius(this);
        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);

        zoomInRect = default;
        zoomOutRect = default;
        infoPillRect = default;

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        var effectiveProvider = mode == VisualMode.ClearDimmed
            ? "AppleDark"
            : MapTileService.NormalizeProvider(model.Provider);
        // Only the dark Carto basemap (and the dark theme) uses a dark backdrop; Amap / Google /
        // Baidu / OpenStreetMap tiles are light basemaps.
        var isDarkBasemap = effectiveProvider == "AppleDark";

        // Placeholder map grid background
        var mapBg = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(40, 255, 255, 255)
            : (isDark || isDarkBasemap) ? Color.Parse("#1C222B") : Color.Parse("#E9EEF2");
        context.FillRectangle(new SolidColorBrush(mapBg), rect);

        // Draw map tiles
        if (!isSuspended)
        {
            var centerLat = EffectiveLat;
            var centerLon = EffectiveLon;
            var (tileLat, tileLon) = MapTileService.UsesGcj02(effectiveProvider)
                ? MapTileService.Wgs84ToGcj02(centerLat, centerLon)
                : (centerLat, centerLon);
            var (centerWorldX, centerWorldY) = MapTileService.LatLonToWorldPixels(tileLat, tileLon, viewZoom);
            var topLeftWorldX = centerWorldX - width * 0.5;
            var topLeftWorldY = centerWorldY - height * 0.5;

            var startTileX = (int)Math.Floor(topLeftWorldX / MapTileService.TileSize);
            var endTileX = (int)Math.Floor((topLeftWorldX + width) / MapTileService.TileSize);
            var startTileY = (int)Math.Floor(topLeftWorldY / MapTileService.TileSize);
            var endTileY = (int)Math.Floor((topLeftWorldY + height) / MapTileService.TileSize);

            for (var tx = startTileX; tx <= endTileX; tx++)
            {
                for (var ty = startTileY; ty <= endTileY; ty++)
                {
                    var bmp = tileService.TryGetTile(effectiveProvider, viewZoom, tx, ty, lifetime.Token, model.BaiduApiKey);
                    if (bmp == null) continue;

                    var drawX = Math.Floor(tx * MapTileService.TileSize - topLeftWorldX);
                    var drawY = Math.Floor(ty * MapTileService.TileSize - topLeftWorldY);
                    var destRect = new Rect(drawX, drawY, MapTileService.TileSize + 0.5, MapTileService.TileSize + 0.5);
                    context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), destRect);
                }
            }
        }

        // Glass / Tint wash
        if (mode == VisualMode.ClearDimmed)
        {
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(52, 20, 22, 26)), rect);
        }
        else if (mode == VisualMode.Tinted)
        {
            var tint = WidgetHelper.ResolveTintColor(this, Colors.White);
            context.FillRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(tint, 0.22)), rect);
        }

        // Center pin (strictly monochrome in ClearDimmed)
        if (model.ShowPin)
        {
            DrawCenterPin(context, new Point(width * 0.5, height * 0.5), mode, isDark);
        }

        // Zoom controls pill (top-right)
        if (model.ShowControls && width >= 140)
        {
            DrawZoomControls(context, rect, mode, isDark);
        }

        // Bottom info pill
        if (model.ShowInfoPill && !string.IsNullOrWhiteSpace(EffectiveName))
        {
            DrawInfoPill(context, rect, mode, isDark);
        }

        // Scale bar (bottom-right, when space allows)
        if (model.ShowScaleBar && width >= 220)
        {
            DrawScaleBar(context, rect, mode, isDark);
        }

        // Subtle outer border
        var borderColor = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(45, 255, 255, 255)
            : isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(borderColor), 1.0), new RoundedRect(rect.Deflate(0.5), Math.Max(0, radius - 0.5)));
    }

    private void DrawCenterPin(DrawingContext context, Point center, VisualMode mode, bool isDark)
    {
        var pinColor = mode switch
        {
            VisualMode.ClearDimmed => Colors.White,
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Accent, Colors.White),
            _ => WidgetHelper.FullColorAccentBlue(isDark),
        };

        // Soft outer halo
        context.DrawEllipse(new SolidColorBrush(WidgetHelper.WithAlpha(pinColor, 0.22)), null, center, 15, 15);
        // White ring
        context.DrawEllipse(Brushes.White, null, center, 8.5, 8.5);
        // Core dot
        context.DrawEllipse(new SolidColorBrush(pinColor), null, center, 6.0, 6.0);
    }

    private void DrawZoomControls(DrawingContext context, Rect rect, VisualMode mode, bool isDark)
    {
        const double btnW = 26;
        const double btnH = 26;
        var pad = 10.0;
        var x = rect.Width - pad - btnW;
        var y = pad;

        var pillRect = new Rect(x, y, btnW, btnH * 2 + 1);
        var pillBg = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(72, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.WithAlpha(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, Colors.White), 0.72),
            _ => isDark ? Color.FromArgb(205, 34, 34, 38) : Color.FromArgb(228, 255, 255, 255),
        };
        var ink = mode switch
        {
            VisualMode.ClearDimmed => Colors.White,
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            _ => isDark ? Colors.White : Color.Parse("#1C1C1E"),
        };
        var divColor = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(65, 255, 255, 255)
            : isDark ? Color.FromArgb(45, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);

        context.DrawRectangle(new SolidColorBrush(pillBg), new Pen(new SolidColorBrush(divColor), 0.8), new RoundedRect(pillRect, 9));

        zoomInRect = new Rect(x, y, btnW, btnH);
        zoomOutRect = new Rect(x, y + btnH + 1, btnW, btnH);

        // Divider
        context.DrawLine(new Pen(new SolidColorBrush(divColor), 0.8), new Point(x + 4, y + btnH + 0.5), new Point(x + btnW - 4, y + btnH + 0.5));

        var glyphPen = new Pen(new SolidColorBrush(ink), 1.6, lineCap: PenLineCap.Round);
        // Plus
        var pc = zoomInRect.Center;
        context.DrawLine(glyphPen, new Point(pc.X - 4.5, pc.Y), new Point(pc.X + 4.5, pc.Y));
        context.DrawLine(glyphPen, new Point(pc.X, pc.Y - 4.5), new Point(pc.X, pc.Y + 4.5));
        // Minus
        var mc = zoomOutRect.Center;
        context.DrawLine(glyphPen, new Point(mc.X - 4.5, mc.Y), new Point(mc.X + 4.5, mc.Y));
    }

    private void DrawInfoPill(DrawingContext context, Rect rect, VisualMode mode, bool isDark)
    {
        var pad = 10.0;
        var name = EffectiveName.Trim();
        var subtitle = EffectiveSubtitle.Trim();
        var hasSub = !string.IsNullOrWhiteSpace(subtitle) && rect.Width >= 220;
        var maxTextW = Math.Max(48, rect.Width - pad * 2 - (model.ShowScaleBar && rect.Width >= 220 ? 84 : 18));

        var pillBg = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(72, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.WithAlpha(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, Colors.White), 0.76),
            _ => isDark ? Color.FromArgb(212, 28, 28, 30) : Color.FromArgb(232, 255, 255, 255),
        };
        var primaryInk = mode switch
        {
            VisualMode.ClearDimmed => Colors.White,
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            _ => isDark ? Colors.White : Color.Parse("#1C1C1E"),
        };
        var secondaryInk = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(200, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Secondary, Color.FromArgb(200, 255, 255, 255)),
            _ => isDark ? Color.Parse("#AEAEB2") : Color.Parse("#636366"),
        };

        var titleFt = new FormattedText(
            name,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            12,
            new SolidColorBrush(primaryInk))
        {
            MaxTextWidth = maxTextW,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

        FormattedText? subFt = null;
        if (hasSub)
        {
            subFt = new FormattedText(
                subtitle,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Normal),
                10.5,
                new SolidColorBrush(secondaryInk))
            {
                MaxTextWidth = maxTextW,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
        }

        var textW = Math.Max(titleFt.Width, subFt?.Width ?? 0);
        var pillW = Math.Min(maxTextW + 20, textW + 20);
        var pillH = hasSub ? titleFt.Height + subFt!.Height + 12 : titleFt.Height + 12;
        infoPillRect = new Rect(pad, rect.Height - pad - pillH, pillW, pillH);

        var border = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(65, 255, 255, 255)
            : isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);
        context.DrawRectangle(new SolidColorBrush(pillBg), new Pen(new SolidColorBrush(border), 0.8), new RoundedRect(infoPillRect, hasSub ? 12 : pillH * 0.5));

        context.DrawText(titleFt, new Point(infoPillRect.Left + 10, infoPillRect.Top + 6));
        if (subFt != null)
        {
            context.DrawText(subFt, new Point(infoPillRect.Left + 10, infoPillRect.Top + 6 + titleFt.Height + 1));
        }
    }

    private void DrawScaleBar(DrawingContext context, Rect rect, VisualMode mode, bool isDark)
    {
        var mpp = MapTileService.MetersPerPixel(EffectiveLat, viewZoom);
        var targetMeters = mpp * 56.0;
        double[] steps = [20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000, 200000, 500000];
        var chosen = steps[0];
        foreach (var s in steps)
        {
            if (s <= targetMeters * 1.35) chosen = s;
            else break;
        }

        var barWidth = Math.Clamp(chosen / mpp, 28, 72);
        var label = chosen >= 1000 ? $"{chosen / 1000:0.#} km" : $"{chosen:0} m";

        var ink = mode == VisualMode.ClearDimmed
            ? Colors.White
            : (isDark || model.Provider is "AppleDark" or "AmapSatellite") ? Colors.White : Color.Parse("#1C1C1E");

        var ft = new FormattedText(
            label,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            10,
            new SolidColorBrush(ink));

        var pad = 12.0;
        var right = rect.Width - pad;
        var bottom = rect.Height - pad;
        var left = right - barWidth;

        context.DrawText(ft, new Point(right - ft.Width, bottom - ft.Height - 5));
        var pen = new Pen(new SolidColorBrush(ink), 1.4, lineCap: PenLineCap.Round);
        context.DrawLine(pen, new Point(left, bottom - 3), new Point(left, bottom));
        context.DrawLine(pen, new Point(left, bottom), new Point(right, bottom));
        context.DrawLine(pen, new Point(right, bottom - 3), new Point(right, bottom));
    }

    protected override void OnDispose()
    {
        try { lifetime.Cancel(); } catch { }
        lifetime.Dispose();
        tileService.Dispose();
    }
}
