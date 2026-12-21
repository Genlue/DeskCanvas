using System.Globalization;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// World Clock ("世界时钟", 2×2 &amp; 4×2): dark charcoal card (#2C2C2E) displaying
/// up to 4 cities with automatic day (white dial) / night (dark dial) styling.
/// </summary>
public sealed class WorldClockView : FixedWidgetBase<WorldClockModel>
{
    public override string? LinkedNativeAppId => "clock";
    private const string ClockStateFileName = "clock_state.json";
    private const int PollEveryTicks = 10; // ~2s fallback check (10 * 200ms)
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private WorldClockModel model => Model;

    private readonly DispatcherTimer reloadDebounceTimer;
    private FileSystemWatcher? stateWatcher;
    private string? watchedPath;
    private IReadOnlyList<WorldClockCity>? syncedCities;
    private IReadOnlyList<WorldClockCity> effectiveCities = WorldClockModel.FallbackCities;
    private bool lastKnownExists;
    private DateTime lastKnownWriteUtc = DateTime.MinValue;
    private long lastKnownLength = -1;
    private bool profileEventSubscribed;
    private int pollTickCounter;

    public WorldClockView() : this(new WorldClockModel(), null) { }

    public WorldClockView(WorldClockModel model, IWidgetSession? session = null) : base(model, session)
    {
        reloadDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        reloadDebounceTimer.Tick += OnReloadDebounceTick;
        ReloadClockState(force: true);
        RecomputeEffectiveCities();
        RegisterTimer(TimeSpan.FromMilliseconds(200), OnClockTick);
    }

    protected override void OnModelUpdated(WorldClockModel previous, WorldClockModel current, WidgetLayout layout)
    {
        RecomputeEffectiveCities();
        InvalidateVisual();
    }

    /// <summary>
    /// Effective city list priority: explicit model cities → native Clock app's world clock
    /// (clock_state.json worldCities, first 4) → built-in fallback list.
    /// </summary>
    private void RecomputeEffectiveCities()
    {
        var explicitCities = model.Cities;
        if (explicitCities is { Count: > 0 })
        {
            effectiveCities = explicitCities.Count > 4 ? explicitCities.Take(4).ToList() : explicitCities;
            return;
        }
        if (syncedCities is { Count: > 0 })
        {
            effectiveCities = syncedCities.Count > 4 ? syncedCities.Take(4).ToList() : syncedCities;
            return;
        }
        effectiveCities = WorldClockModel.FallbackCities;
    }

    protected override void OnAttached()
    {
        SubscribeProfileChanged();
        SetupWatcher();
        if (ReloadClockState(force: true))
            InvalidateVisual();
    }

    protected override void OnDetached()
    {
        UnsubscribeProfileChanged();
        reloadDebounceTimer.Stop();
        DisposeWatcher();
    }

    protected override void OnDispose()
    {
        UnsubscribeProfileChanged();
        reloadDebounceTimer.Stop();
        reloadDebounceTimer.Tick -= OnReloadDebounceTick;
        DisposeWatcher();
    }

    private void OnClockTick()
    {
        if (++pollTickCounter >= PollEveryTicks)
        {
            pollTickCounter = 0;
            CheckClockStateChanged();
        }
        InvalidateVisual();
    }

    private void SubscribeProfileChanged()
    {
        if (profileEventSubscribed || IsDisposed) return;
        Const.ActiveProfileChanged += OnActiveProfileChanged;
        profileEventSubscribed = true;
    }

    private void UnsubscribeProfileChanged()
    {
        if (!profileEventSubscribed) return;
        Const.ActiveProfileChanged -= OnActiveProfileChanged;
        profileEventSubscribed = false;
    }

    private void OnActiveProfileChanged(string _)
    {
        if (IsDisposed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsDisposed) return;
            if (IsAttached) SetupWatcher();
            else watchedPath = GetClockStatePath();
            if (ReloadClockState(force: true))
                InvalidateVisual();
        });
    }

    private static string GetClockStatePath() => Path.Combine(Const.ActiveProfileFolder, ClockStateFileName);

    private void SetupWatcher()
    {
        DisposeWatcher();
        var path = GetClockStatePath();
        watchedPath = path;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;

            var watcher = new FileSystemWatcher(dir, ClockStateFileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnStateFileChanged;
            watcher.Created += OnStateFileChanged;
            watcher.Deleted += OnStateFileChanged;
            watcher.Renamed += OnStateFileRenamed;
            stateWatcher = watcher;
        }
        catch
        {
            // Lightweight timestamp poll covers environments where FileSystemWatcher is unavailable.
        }
    }

    private void DisposeWatcher()
    {
        var watcher = stateWatcher;
        stateWatcher = null;
        if (watcher == null) return;
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnStateFileChanged;
            watcher.Created -= OnStateFileChanged;
            watcher.Deleted -= OnStateFileChanged;
            watcher.Renamed -= OnStateFileRenamed;
            watcher.Dispose();
        }
        catch { }
    }

    private void OnStateFileChanged(object sender, FileSystemEventArgs e) => ScheduleReloadFromBackground();

    private void OnStateFileRenamed(object sender, RenamedEventArgs e) => ScheduleReloadFromBackground();

    private void ScheduleReloadFromBackground()
    {
        if (IsDisposed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsDisposed || !IsAttached) return;
            reloadDebounceTimer.Stop();
            reloadDebounceTimer.Start();
        });
    }

    private void OnReloadDebounceTick(object? sender, EventArgs e)
    {
        reloadDebounceTimer.Stop();
        if (IsDisposed) return;
        if (ReloadClockState(force: true))
            InvalidateVisual();
    }

    private void CheckClockStateChanged()
    {
        var path = GetClockStatePath();
        if (!string.Equals(path, watchedPath, StringComparison.OrdinalIgnoreCase))
        {
            SetupWatcher();
            ReloadClockState(force: true);
            return;
        }

        if (stateWatcher == null)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                SetupWatcher();
        }

        var exists = File.Exists(path);
        var writeUtc = DateTime.MinValue;
        long length = -1;
        if (exists)
        {
            try
            {
                var fi = new FileInfo(path);
                writeUtc = fi.LastWriteTimeUtc;
                length = fi.Length;
            }
            catch
            {
                return;
            }
        }

        if (exists != lastKnownExists || writeUtc != lastKnownWriteUtc || length != lastKnownLength)
            ReloadClockState(force: false);
    }

    private bool ReloadClockState(bool force)
    {
        var path = GetClockStatePath();
        var exists = File.Exists(path);
        if (!exists)
        {
            var changed = syncedCities != null || lastKnownExists || force;
            syncedCities = null;
            lastKnownExists = false;
            lastKnownWriteUtc = DateTime.MinValue;
            lastKnownLength = -1;
            RecomputeEffectiveCities();
            return changed;
        }

        DateTime writeUtc;
        long length;
        try
        {
            var fi = new FileInfo(path);
            writeUtc = fi.LastWriteTimeUtc;
            length = fi.Length;
        }
        catch
        {
            return false;
        }

        if (!force && lastKnownExists && writeUtc == lastKnownWriteUtc && length == lastKnownLength)
            return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var parsed = ParseWorldCities(doc.RootElement);
            syncedCities = parsed is { Count: > 0 } ? parsed : null;
            lastKnownExists = true;
            lastKnownWriteUtc = writeUtc;
            lastKnownLength = length;
            RecomputeEffectiveCities();
            return true;
        }
        catch (IOException)
        {
            // Transient lock/mid-write: keep previous snapshot so next debounce/poll retries.
            return false;
        }
        catch
        {
            syncedCities = null;
            lastKnownExists = true;
            lastKnownWriteUtc = writeUtc;
            lastKnownLength = length;
            RecomputeEffectiveCities();
            return true;
        }
    }

    private static List<WorldClockCity>? ParseWorldCities(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("worldCities", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<WorldClockCity>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var tzId = ReadJsonString(item, "ianaTimeZone") ?? ReadJsonString(item, "timeZoneId");
            if (string.IsNullOrWhiteSpace(tzId)) continue;

            var cityName = ReadJsonString(item, "cityName") ?? ReadJsonString(item, "displayName");
            var shortName = ReadJsonString(item, "shortName") ?? ReadJsonString(item, "shortCode");

            var displayName = !string.IsNullOrWhiteSpace(cityName) ? cityName : shortName;
            if (string.IsNullOrWhiteSpace(displayName)) continue;

            var shortCode = !string.IsNullOrWhiteSpace(shortName) ? shortName : displayName;
            list.Add(new WorldClockCity(displayName.Trim(), shortCode.Trim(), tzId.Trim()));
        }
        return list;
    }

    private static string? ReadJsonString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var val = prop.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }
        return null;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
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
            context.FillRectangle(new SolidColorBrush(isDark ? Color.Parse("#1C1C1E") : Color.Parse("#2C2C2E")), rect);
        }

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var cities = effectiveCities;
        var localNow = DateTime.Now;

        if (size == DiscreteSize.Medium4x2)
            RenderMediumRow4(context, w, h, cities, localNow, mode, monoFg);
        else
            RenderSmallGrid2x2(context, w, h, cities, localNow, mode, monoFg);
    }

    private static void RenderSmallGrid2x2(
        DrawingContext ctx, double w, double h, IReadOnlyList<WorldClockCity> cities,
        DateTime localNow, VisualMode mode, Color monoFg)
    {
        var count = Math.Min(4, cities.Count);
        if (count <= 0) return;

        var pad = Math.Clamp(Math.Min(w, h) * 0.068, 10, 16);
        var fullW = Math.Max(1, w - pad * 2);
        var fullH = Math.Max(1, h - pad * 2);
        var cols = count == 1 ? 1 : 2;
        var rows = count <= 2 ? 1 : 2;
        var cellW = fullW / cols;
        var cellH = fullH / rows;
        var dialR = Math.Min(cellW, cellH) * (count == 1 ? 0.38 : 0.445);

        for (var i = 0; i < count; i++)
        {
            double cx, cy;
            if (count == 1)
            {
                cx = w * 0.5;
                cy = h * 0.5;
            }
            else if (count == 2)
            {
                cx = pad + i * cellW + cellW * 0.5;
                cy = h * 0.5;
            }
            else if (count == 3 && i == 2)
            {
                cx = w * 0.5;
                cy = pad + cellH + cellH * 0.5;
            }
            else
            {
                var col = i % 2;
                var row = i / 2;
                cx = pad + col * cellW + cellW * 0.5;
                cy = pad + row * cellH + cellH * 0.5;
            }
            var city = cities[i];
            var cityTime = ConvertToCityTime(localNow, city.TimeZoneId);
            if (cityTime.HasValue)
                DrawMiniDial(ctx, new Point(cx, cy), dialR, cityTime.Value, city.ShortCode, showInsideCode: true, mode, monoFg);
            else
                DrawInvalidDial(ctx, new Point(cx, cy), dialR, city.ShortCode, mode, monoFg);
        }
    }

    private static void RenderMediumRow4(
        DrawingContext ctx, double w, double h, IReadOnlyList<WorldClockCity> cities,
        DateTime localNow, VisualMode mode, Color monoFg)
    {
        var count = Math.Min(4, cities.Count);
        if (count <= 0) return;

        var padX = Math.Clamp(w * 0.036, 12, 18);
        var padTop = Math.Clamp(h * 0.085, 12, 18);
        var colW = (w - padX * 2) / count;
        var dialR = Math.Min(colW * 0.43, h * 0.255);
        var dialCy = padTop + dialR;

        var titleBrush = new SolidColorBrush(mode == VisualMode.FullColor ? Colors.White : monoFg);
        var subBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? Color.Parse("#8E8E93")
            : WidgetHelper.WithAlpha(monoFg, 0.58));

        var titleTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);
        var subTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium);

        var titleSize = Math.Clamp(h * 0.088, 11.5, 15.0);
        var subSize = Math.Clamp(h * 0.078, 10.5, 13.5);

        for (var i = 0; i < count; i++)
        {
            var city = cities[i];
            var cx = padX + colW * i + colW * 0.5;
            var (cityTime, dayRel, offsetLabel) = ConvertCityDetails(localNow, city.TimeZoneId);

            if (cityTime.HasValue)
                DrawMiniDial(ctx, new Point(cx, dialCy), dialR, cityTime.Value, city.ShortCode, showInsideCode: false, mode, monoFg);
            else
                DrawInvalidDial(ctx, new Point(cx, dialCy), dialR, city.ShortCode, mode, monoFg);

            var textY = dialCy + dialR + Math.Clamp(h * 0.055, 7, 12);

            var nameFt = new FormattedText(city.DisplayName, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, titleTypeface, titleSize, titleBrush)
            {
                MaxTextWidth = colW - 4,
                MaxTextHeight = titleSize * 1.5,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            ctx.DrawText(nameFt, new Point(cx - nameFt.Width * 0.5, textY));

            var dayFt = new FormattedText(dayRel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, subTypeface, subSize, subBrush);
            ctx.DrawText(dayFt, new Point(cx - dayFt.Width * 0.5, textY + nameFt.Height + 1));

            var offFt = new FormattedText(offsetLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, subTypeface, subSize, subBrush);
            ctx.DrawText(offFt, new Point(cx - offFt.Width * 0.5, textY + nameFt.Height + dayFt.Height + 1));
        }
    }

    private static void DrawMiniDial(
        DrawingContext ctx, Point center, double r, DateTime cityTime,
        string shortCode, bool showInsideCode, VisualMode mode, Color monoFg)
    {
        // Apple World Clock rule: 06:00 - 17:59 = white day dial; 18:00 - 05:59 = dark night dial
        var isDay = cityTime.Hour is >= 6 and < 18;

        Color dialBg;
        Color ink;
        Color codeColor;
        Color secColor;

        if (mode == VisualMode.FullColor)
        {
            dialBg = isDay ? Colors.White : Color.Parse("#3A3A3C");
            ink = isDay ? Color.Parse("#1C1C1E") : Colors.White;
            codeColor = isDay ? Color.Parse("#8E8E93") : Color.Parse("#AEAEB2");
            secColor = Color.Parse("#FF9500");
        }
        else
        {
            dialBg = WidgetHelper.WithAlpha(monoFg, isDay ? 0.18 : 0.07);
            ink = monoFg;
            codeColor = WidgetHelper.WithAlpha(monoFg, 0.58);
            secColor = WidgetHelper.WithAlpha(monoFg, 0.85);
        }

        ctx.DrawEllipse(new SolidColorBrush(dialBg), null, center, r, r);

        var inkBrush = new SolidColorBrush(ink);
        var numR = r * 0.77;
        var numSize = Math.Max(7.0, r * 0.235);
        var numTypeface = new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold);

        for (var hNum = 1; hNum <= 12; hNum++)
        {
            var angle = (hNum * 30.0 - 90.0) * Math.PI / 180.0;
            var ft = new FormattedText(hNum.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, numTypeface, numSize, inkBrush);
            ctx.DrawText(ft, new Point(center.X + Math.Cos(angle) * numR - ft.Width * 0.5, center.Y + Math.Sin(angle) * numR - ft.Height * 0.5));
        }

        if (showInsideCode && !string.IsNullOrWhiteSpace(shortCode))
        {
            var codeFt = new FormattedText(
                shortCode,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                Math.Max(7.5, r * 0.23),
                new SolidColorBrush(codeColor));
            ctx.DrawText(codeFt, new Point(center.X - codeFt.Width * 0.5, center.Y - r * 0.42));
        }

        var sec = cityTime.Second + cityTime.Millisecond / 1000.0;
        var min = cityTime.Minute + sec / 60.0;
        var hr = (cityTime.Hour % 12) + min / 60.0;

        var hrAngle = (hr * 30.0 - 90.0) * Math.PI / 180.0;
        var minAngle = (min * 6.0 - 90.0) * Math.PI / 180.0;
        var secAngle = (sec * 6.0 - 90.0) * Math.PI / 180.0;

        DrawSimpleHand(ctx, center, hrAngle, r * 0.52, Math.Max(1.8, r * 0.068), inkBrush);
        DrawSimpleHand(ctx, center, minAngle, r * 0.80, Math.Max(1.5, r * 0.056), inkBrush);

        var secBrush = new SolidColorBrush(secColor);
        var secPen = new Pen(secBrush, Math.Max(1.0, r * 0.028), lineCap: PenLineCap.Round);
        var cos = Math.Cos(secAngle);
        var sin = Math.Sin(secAngle);
        ctx.DrawLine(
            secPen,
            new Point(center.X - cos * r * 0.16, center.Y - sin * r * 0.16),
            new Point(center.X + cos * r * 0.86, center.Y + sin * r * 0.86));
        ctx.DrawEllipse(secBrush, null, center, Math.Max(1.8, r * 0.058), Math.Max(1.8, r * 0.058));
        ctx.DrawEllipse(new SolidColorBrush(dialBg), null, center, Math.Max(0.9, r * 0.025), Math.Max(0.9, r * 0.025));
    }

    private static void DrawSimpleHand(DrawingContext ctx, Point c, double angle, double len, double width, IBrush brush)
    {
        var pen = new Pen(brush, width, lineCap: PenLineCap.Round);
        ctx.DrawLine(pen, c, new Point(c.X + Math.Cos(angle) * len, c.Y + Math.Sin(angle) * len));
    }

    private static void DrawInvalidDial(
        DrawingContext ctx, Point center, double r, string shortCode, VisualMode mode, Color monoFg)
    {
        var dialBg = mode == VisualMode.FullColor ? Color.Parse("#3A3A3C") : WidgetHelper.WithAlpha(monoFg, 0.07);
        var ink = mode == VisualMode.FullColor ? Color.Parse("#8E8E93") : WidgetHelper.WithAlpha(monoFg, 0.58);
        ctx.DrawEllipse(new SolidColorBrush(dialBg), null, center, r, r);

        var label = string.IsNullOrWhiteSpace(shortCode) ? "时区无效" : $"{shortCode}\n--:--";
        var ft = new FormattedText(
            label,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            Math.Max(8.5, r * 0.25),
            new SolidColorBrush(ink));
        ctx.DrawText(ft, new Point(center.X - ft.Width * 0.5, center.Y - ft.Height * 0.5));
    }

    private static DateTime? ConvertToCityTime(DateTime localNow, string tzId)
    {
        if (string.IsNullOrWhiteSpace(tzId)) return null;
        var tz = ResolveTimeZone(tzId);
        if (tz == null) return null;
        try
        {
            return TimeZoneInfo.ConvertTime(localNow, tz);
        }
        catch
        {
            return null;
        }
    }

    private static TimeZoneInfo? ResolveTimeZone(string tzId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(tzId);
        }
        catch
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(tzId, out var winId))
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(winId); } catch { }
            }
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(tzId, out var ianaId))
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(ianaId); } catch { }
            }
            return null;
        }
    }

    private static (DateTime? CityTime, string DayRel, string OffsetLabel) ConvertCityDetails(DateTime localNow, string tzId)
    {
        var cityTime = ConvertToCityTime(localNow, tzId);
        if (!cityTime.HasValue)
            return (null, "时区无效", "--");

        var ct = cityTime.Value;
        var dayDiff = (ct.Date - localNow.Date).Days;
        var dayRel = dayDiff switch
        {
            > 0 => "明天",
            < 0 => "昨天",
            _ => "今天",
        };

        var diff = ct - localNow;
        var totalMinutes = (int)Math.Round(diff.TotalMinutes);
        string offLabel;
        if (totalMinutes == 0)
        {
            offLabel = "0小时";
        }
        else
        {
            var sign = totalMinutes > 0 ? "+" : "-";
            var absMin = Math.Abs(totalMinutes);
            var hrs = absMin / 60;
            var mins = absMin % 60;
            offLabel = mins == 0 ? $"{sign}{hrs}小时" : $"{sign}{hrs}:{mins:D2}";
        }
        return (ct, dayRel, offLabel);
    }

}
