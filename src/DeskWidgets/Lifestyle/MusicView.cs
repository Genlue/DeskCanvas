using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using Music.Models;
using Music.Services;
using SkiaSharp;

namespace DeskWidgets.Views;

/// <summary>
/// Faithful iOS Apple Music widget replica for macOS 27 Golden Gate:
/// - Small (2×2): Full-bleed album artwork with soft bottom scrim, Apple Music badge, title/artist, floating play/pause pill.
/// - Medium (4×2): Dynamic album-art dominant color backdrop (or signature #FA243C Apple Music red when idle),
///   rounded-square album cover with shadow, title/artist, interactive progress scrubber, and iOS transport controls.
/// - Large (4×4): Studio Now Playing card with large cover art, source badge, live scrubber with timestamps,
///   prominent transport controls, and live playing indicator.
/// </summary>
public sealed class MusicView : FixedWidgetBase<MusicModel>
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    // Signature Apple Music crimson palette
    private static readonly Color AppleMusicRed = Color.Parse("#FA243C");
    private static readonly Color AppleMusicPink = Color.Parse("#FB5C74");
    private static readonly Color AppleMusicDeep = Color.Parse("#B8122A");

    // Authentic double-beamed Apple Music note vector (24×24 viewBox)
    private static readonly StreamGeometry AppleMusicNoteGeo = StreamGeometry.Parse(
        "M 19 3.2 L 9.4 5.1 C 8.6 5.26 8 5.95 8 6.76 L 8 15.8 C 7.25 15.4 6.3 15.25 5.3 15.5 C 3.55 15.95 2.4 17.35 2.75 18.75 C 3.1 20.15 4.8 20.9 6.55 20.45 C 8.1 20.05 9.2 18.9 9.2 17.55 L 9.2 9.75 L 17.8 8.0 L 17.8 14.0 C 17.05 13.6 16.1 13.45 15.1 13.7 C 13.35 14.15 12.2 15.55 12.55 16.95 C 12.9 18.35 14.6 19.1 16.35 18.65 C 17.9 18.25 19.0 17.1 19.0 15.75 L 19.0 3.2 Z");

    private static readonly StreamGeometry PlayGeo = StreamGeometry.Parse(
        "M 7.5 5.2 C 7.5 4.45 8.32 4.0 8.95 4.38 L 19.1 10.68 C 19.7 11.05 19.7 11.95 19.1 12.32 L 8.95 18.62 C 8.32 19.0 7.5 18.55 7.5 17.8 Z");

    private static readonly StreamGeometry PauseGeo = StreamGeometry.Parse(
        "M 6.5 5 C 6.5 4.45 6.95 4 7.5 4 L 9.8 4 C 10.35 4 10.8 4.45 10.8 5 L 10.8 19 C 10.8 19.55 10.35 20 9.8 20 L 7.5 20 C 6.95 20 6.5 19.55 6.5 19 Z M 13.2 5 C 13.2 4.45 13.65 4 14.2 4 L 16.5 4 C 17.05 4 17.5 4.45 17.5 5 L 17.5 19 C 17.5 19.55 17.05 20 16.5 20 L 14.2 20 C 13.65 20 13.2 19.55 13.2 19 Z");

    private static readonly StreamGeometry NextGeo = StreamGeometry.Parse(
        "M 4.5 6.2 C 4.5 5.5 5.25 5.08 5.85 5.45 L 13.4 10.25 C 13.95 10.6 13.95 11.4 13.4 11.75 L 5.85 16.55 C 5.25 16.92 4.5 16.5 4.5 15.8 Z M 13.2 6.2 C 13.2 5.5 13.95 5.08 14.55 5.45 L 22.1 10.25 C 22.65 10.6 22.65 11.4 22.1 11.75 L 14.55 16.55 C 13.95 16.92 13.2 16.5 13.2 15.8 Z");

    private static readonly StreamGeometry PrevGeo = StreamGeometry.Parse(
        "M 19.5 6.2 C 19.5 5.5 18.75 5.08 18.15 5.45 L 10.6 10.25 C 10.05 10.6 10.05 11.4 10.6 11.75 L 18.15 16.55 C 18.75 16.92 19.5 16.5 19.5 15.8 Z M 10.8 6.2 C 10.8 5.5 10.05 5.08 9.45 5.45 L 1.9 10.25 C 1.35 10.6 1.35 11.4 1.9 11.75 L 9.45 16.55 C 10.05 16.92 10.8 16.5 10.8 15.8 Z");

    private MusicModel model => Model;
    private bool disposed => IsDisposed;
    private bool suspended => IsSuspended;
    private readonly MediaManagerService mediaService;
    private MediaTrackInfo currentTrack = new();

    private Bitmap? albumBitmap;
    private byte[]? lastThumbBytes;
    private Bitmap? defaultCoverBitmap;
    private string? loadedDefaultCoverPath;
    private Color artDominant = AppleMusicRed;
    private Color artSecondary = AppleMusicDeep;

    private TimeSpan displayPosition = TimeSpan.Zero;
    private TimeSpan displayDuration = TimeSpan.Zero;
    private DateTime lastTimelineSyncUtc = DateTime.UtcNow;

    private readonly DispatcherTimer tickTimer;

    // Interactive hit zones rebuilt on Render
    private Rect playPauseHit;
    private Rect prevHit;
    private Rect nextHit;
    private Rect progressBarHit;
    private string? hoveredControl;

    public MusicView() : this(new MusicModel()) { }

    public MusicView(MusicModel model) : base(model)
    {
        ClipToBounds = true;

        mediaService = new MediaManagerService();
        mediaService.TrackChanged += OnTrackChanged;
        mediaService.TimelineChanged += OnTimelineChanged;
        ApplyPlayerRules();

        tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        tickTimer.Tick += OnTick;

        PointerMoved += OnPointerMoved;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;

        ReloadDefaultCoverIfNeeded();
    }

    protected override void OnModelUpdated(MusicModel previous, MusicModel current, WidgetLayout layout)
    {
        ApplyPlayerRules();
        ReloadDefaultCoverIfNeeded();
    }

    /// <summary>
    /// Pushes the configured player matching rules into the shared media engine. With
    /// <see cref="MusicModel.AutoDetect"/> off the rules are dropped so the engine falls back
    /// to the most active session without filtering by source app.
    /// </summary>
    private void ApplyPlayerRules()
    {
        var rules = Model.AutoDetect && Model.PlayerRules is { Count: > 0 } configured
            ? configured
            : Enumerable.Empty<PlayerRule>();
        mediaService.UpdateRules(rules);
    }

    private void ReloadDefaultCoverIfNeeded()
    {
        var path = (model.DefaultCoverPath ?? string.Empty).Trim();
        if (string.Equals(path, loadedDefaultCoverPath, StringComparison.OrdinalIgnoreCase))
            return;

        loadedDefaultCoverPath = path;
        var oldBmp = defaultCoverBitmap;
        defaultCoverBitmap = null;

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using var fs = File.OpenRead(path);
                defaultCoverBitmap = new Bitmap(fs);
            }
            catch
            {
                defaultCoverBitmap = null;
            }
        }

        oldBmp?.Dispose();
    }

    protected override void OnAttached()
    {
        if (disposed) return;
        mediaService.PublishCurrentTrack();
        if (!suspended && currentTrack.IsPlaying)
            tickTimer.Start();
        InvalidateVisual();
    }

    protected override void OnDetached() => tickTimer.Stop();

    protected override void OnSuspend()
    {
        tickTimer.Stop();
        mediaService.PausePolling();
    }

    protected override void OnResume()
    {
        mediaService.ResumePolling();
        if (currentTrack.IsPlaying)
            tickTimer.Start();
    }

    private void OnTrackChanged(MediaTrackInfo track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            currentTrack = track ?? new MediaTrackInfo();
            displayPosition = currentTrack.Position;
            displayDuration = currentTrack.Duration;
            lastTimelineSyncUtc = DateTime.UtcNow;

            UpdateArtwork(currentTrack.ThumbnailData);

            if (currentTrack.IsPlaying && !suspended)
                tickTimer.Start();
            else
                tickTimer.Stop();

            InvalidateVisual();
        });
    }

    private void OnTimelineChanged(TimeSpan position, TimeSpan duration)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            displayPosition = position;
            displayDuration = duration;
            lastTimelineSyncUtc = DateTime.UtcNow;
            InvalidateVisual();
        });
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (disposed || !currentTrack.IsPlaying) return;
        InvalidateVisual();
    }

    private TimeSpan GetInterpolatedPosition()
    {
        if (!currentTrack.IsPlaying) return displayPosition;
        var elapsed = DateTime.UtcNow - lastTimelineSyncUtc;
        var pos = displayPosition + elapsed;
        if (displayDuration > TimeSpan.Zero && pos > displayDuration)
            pos = displayDuration;
        return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
    }

    private void UpdateArtwork(byte[]? bytes)
    {
        if (ReferenceEquals(bytes, lastThumbBytes)) return;
        if (bytes != null && lastThumbBytes != null && bytes.Length == lastThumbBytes.Length && bytes.AsSpan().SequenceEqual(lastThumbBytes))
            return;

        lastThumbBytes = bytes;
        var oldBmp = albumBitmap;
        albumBitmap = null;

        if (bytes == null || bytes.Length == 0)
        {
            artDominant = AppleMusicRed;
            artSecondary = AppleMusicDeep;
            oldBmp?.Dispose();
            return;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            albumBitmap = new Bitmap(ms);
            ExtractDominantColors(bytes);
        }
        catch
        {
            albumBitmap = null;
            artDominant = AppleMusicRed;
            artSecondary = AppleMusicDeep;
        }
        finally
        {
            oldBmp?.Dispose();
        }
    }

    private void ExtractDominantColors(byte[] imageBytes)
    {
        try
        {
            using var src = SKBitmap.Decode(imageBytes);
            if (src == null || src.Width <= 0 || src.Height <= 0)
            {
                artDominant = AppleMusicRed;
                artSecondary = AppleMusicDeep;
                return;
            }

            // Downsample to 24×24 for instant, smooth dominant color extraction
            var info = new SKImageInfo(24, 24, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var small = src.Resize(info, SKSamplingOptions.Default);
            if (small == null) return;

            double sumR = 0, sumG = 0, sumB = 0, totalWeight = 0;
            double vibrantR = 0, vibrantG = 0, vibrantB = 0, vibrantW = 0;

            for (int y = 0; y < small.Height; y++)
            {
                for (int x = 0; x < small.Width; x++)
                {
                    var px = small.GetPixel(x, y);
                    double r = px.Red / 255.0;
                    double g = px.Green / 255.0;
                    double b = px.Blue / 255.0;
                    double max = Math.Max(r, Math.Max(g, b));
                    double min = Math.Min(r, Math.Min(g, b));
                    double sat = max > 0.001 ? (max - min) / max : 0;
                    double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;

                    double w = 1.0 + sat * 3.0;
                    sumR += r * w;
                    sumG += g * w;
                    sumB += b * w;
                    totalWeight += w;

                    if (sat > 0.25 && lum > 0.14 && lum < 0.85)
                    {
                        double vw = sat * sat * 4.0;
                        vibrantR += r * vw;
                        vibrantG += g * vw;
                        vibrantB += b * vw;
                        vibrantW += vw;
                    }
                }
            }

            double avgR = vibrantW > 0.5 ? vibrantR / vibrantW : (totalWeight > 0 ? sumR / totalWeight : 0.75);
            double avgG = vibrantW > 0.5 ? vibrantG / vibrantW : (totalWeight > 0 ? sumG / totalWeight : 0.14);
            double avgB = vibrantW > 0.5 ? vibrantB / vibrantW : (totalWeight > 0 ? sumB / totalWeight : 0.24);

            // Keep backdrop rich and cinematic (never washed-out white or pitch black)
            double lumFinal = 0.2126 * avgR + 0.7152 * avgG + 0.0722 * avgB;
            if (lumFinal > 0.56)
            {
                double scale = 0.52 / lumFinal;
                avgR *= scale;
                avgG *= scale;
                avgB *= scale;
            }
            else if (lumFinal < 0.12)
            {
                avgR = Math.Min(1.0, avgR + 0.10);
                avgG = Math.Min(1.0, avgG + 0.10);
                avgB = Math.Min(1.0, avgB + 0.12);
            }

            byte r1 = (byte)Math.Clamp((int)Math.Round(avgR * 255), 24, 225);
            byte g1 = (byte)Math.Clamp((int)Math.Round(avgG * 255), 24, 225);
            byte b1 = (byte)Math.Clamp((int)Math.Round(avgB * 255), 28, 225);

            byte r2 = (byte)Math.Clamp((int)Math.Round(r1 * 0.56), 14, 180);
            byte g2 = (byte)Math.Clamp((int)Math.Round(g1 * 0.56), 14, 180);
            byte b2 = (byte)Math.Clamp((int)Math.Round(b1 * 0.62), 18, 190);

            artDominant = Color.FromRgb(r1, g1, b1);
            artSecondary = Color.FromRgb(r2, g2, b2);
        }
        catch
        {
            artDominant = AppleMusicRed;
            artSecondary = AppleMusicDeep;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var pt = e.GetPosition(this);
        string? nextHover = null;
        if (playPauseHit.Contains(pt)) nextHover = "play";
        else if (prevHit.Contains(pt)) nextHover = "prev";
        else if (nextHit.Contains(pt)) nextHover = "next";
        else if (progressBarHit.Contains(pt)) nextHover = "progress";

        if (nextHover != hoveredControl)
        {
            hoveredControl = nextHover;
            Cursor = nextHover != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        if (hoveredControl != null)
        {
            hoveredControl = null;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed) return;
        var pt = e.GetPosition(this);

        if (playPauseHit.Contains(pt))
        {
            e.Handled = true;
            _ = mediaService.TogglePlayPauseAsync();
            return;
        }
        if (prevHit.Contains(pt))
        {
            e.Handled = true;
            _ = mediaService.SkipPreviousAsync();
            return;
        }
        if (nextHit.Contains(pt))
        {
            e.Handled = true;
            _ = mediaService.SkipNextAsync();
            return;
        }
        if (progressBarHit.Contains(pt) && displayDuration > TimeSpan.Zero)
        {
            e.Handled = true;
            double ratio = Math.Clamp((pt.X - progressBarHit.X) / Math.Max(1, progressBarHit.Width), 0, 1);
            var target = TimeSpan.FromSeconds(displayDuration.TotalSeconds * ratio);
            displayPosition = target;
            lastTimelineSyncUtc = DateTime.UtcNow;
            InvalidateVisual();
            _ = mediaService.SeekAsync(target);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        playPauseHit = default;
        prevHit = default;
        nextHit = default;
        progressBarHit = default;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var cardClip = context.PushClip(new RoundedRect(rect, radius));

        ReloadDefaultCoverIfNeeded();

        bool hasTrack = currentTrack.HasTrack;
        var effectiveArt = hasTrack ? (albumBitmap ?? defaultCoverBitmap) : defaultCoverBitmap;
        string defaultTitle = !string.IsNullOrWhiteSpace(model.DefaultTitle) ? model.DefaultTitle : "Apple Music";
        string defaultSubtitle = !string.IsNullOrWhiteSpace(model.DefaultSubtitle) ? model.DefaultSubtitle : "轻点播放音乐";
        string title = hasTrack ? currentTrack.Title : defaultTitle;
        string artist = hasTrack
            ? (!string.IsNullOrWhiteSpace(currentTrack.Artist)
                ? currentTrack.Artist
                : (!string.IsNullOrWhiteSpace(currentTrack.AlbumTitle) ? currentTrack.AlbumTitle : "正在播放"))
            : defaultSubtitle;

        // 1. Paint backdrop according to visual mode, Dark Mode & ThemeStyle
        bool isFullBleedSmall = size == DiscreteSize.Small2x2 && model.FullBleedSmallArt && effectiveArt != null;
        PaintBackdrop(context, rect, mode, isDark, hasTrack, isFullBleedSmall, effectiveArt);
        PaintAmbientGlow(context, rect, size, mode, isDark, hasTrack, isFullBleedSmall);

        // Foreground palette
        Color inkPrimary;
        Color inkSecondary;
        Color pillBg;
        Color pillHoverBg;
        Color badgeAccent;

        if (mode == VisualMode.Tinted)
        {
            inkPrimary = WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White);
            inkSecondary = WidgetHelper.WithAlpha(inkPrimary, 0.72);
            pillBg = WidgetHelper.WithAlpha(inkPrimary, 0.16);
            pillHoverBg = WidgetHelper.WithAlpha(inkPrimary, 0.28);
            badgeAccent = inkPrimary;
        }
        else if (mode == VisualMode.ClearDimmed)
        {
            inkPrimary = Colors.White;
            inkSecondary = Color.FromArgb(200, 255, 255, 255);
            pillBg = Color.FromArgb(52, 255, 255, 255);
            pillHoverBg = Color.FromArgb(88, 255, 255, 255);
            badgeAccent = Colors.White;
        }
        else if ((isDark || string.Equals(model.ThemeStyle, "Minimal", StringComparison.OrdinalIgnoreCase)) && !isFullBleedSmall)
        {
            inkPrimary = WidgetHelper.FullColorPrimaryInk(isDark);
            inkSecondary = WidgetHelper.FullColorSecondaryInk(isDark);
            pillBg = isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0);
            pillHoverBg = isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0);
            badgeAccent = AppleMusicRed;
        }
        else
        {
            inkPrimary = Colors.White;
            inkSecondary = Color.FromArgb(205, 255, 255, 255);
            pillBg = Color.FromArgb(58, 255, 255, 255);
            pillHoverBg = Color.FromArgb(95, 255, 255, 255);
            badgeAccent = Colors.White;
        }

        switch (size)
        {
            case DiscreteSize.Small2x2:
                RenderSmall2x2(context, w, h, title, artist, effectiveArt, isDark, isFullBleedSmall, inkPrimary, inkSecondary, pillBg, pillHoverBg, badgeAccent);
                break;
            case DiscreteSize.Medium4x2:
                RenderMedium4x2(context, w, h, title, artist, hasTrack, effectiveArt, isDark, inkPrimary, inkSecondary, pillBg, pillHoverBg, badgeAccent);
                break;
            default:
                RenderLarge4x4(context, w, h, title, artist, hasTrack, effectiveArt, isDark, inkPrimary, inkSecondary, pillBg, pillHoverBg, badgeAccent);
                break;
        }
    }

    private void PaintBackdrop(DrawingContext context, Rect rect, VisualMode mode, bool isDark, bool hasTrack, bool isFullBleedSmall, Bitmap? effectiveArt)
    {
        if (isFullBleedSmall && effectiveArt != null)
        {
            // Full-bleed aspect-fill album cover
            DrawAspectFillBitmap(context, effectiveArt, rect, 0);

            // Subtle top vignette for badge readability + rich bottom scrim for title/controls
            var scrim = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(55, 0, 0, 0), 0.0),
                    new GradientStop(Color.FromArgb(12, 0, 0, 0), 0.32),
                    new GradientStop(Color.FromArgb(95, 0, 0, 0), 0.65),
                    new GradientStop(Color.FromArgb(210, 0, 0, 0), 1.0),
                ]
            };
            context.FillRectangle(scrim, rect);
            return;
        }

        if (mode != VisualMode.FullColor)
            return;

        // Dark mode uses the same dark card backdrop as other full-color widgets
        if (isDark || string.Equals(model.ThemeStyle, "Minimal", StringComparison.OrdinalIgnoreCase))
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
            return;
        }

        Color topCol, midCol, botCol;
        if (!hasTrack || string.Equals(model.ThemeStyle, "AppleRed", StringComparison.OrdinalIgnoreCase))
        {
            topCol = AppleMusicPink;
            midCol = AppleMusicRed;
            botCol = AppleMusicDeep;
        }
        else
        {
            topCol = artDominant;
            midCol = Color.FromRgb(
                (byte)((artDominant.R + artSecondary.R) / 2),
                (byte)((artDominant.G + artSecondary.G) / 2),
                (byte)((artDominant.B + artSecondary.B) / 2));
            botCol = artSecondary;
        }

        var bg = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.05, 0.0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.95, 1.0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(topCol, 0.0),
                new GradientStop(midCol, 0.48),
                new GradientStop(botCol, 1.0),
            ]
        };
        context.FillRectangle(bg, rect);

        // Subtle iOS specular top sheen
        var sheen = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(34, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0),
            ]
        };
        context.FillRectangle(sheen, rect);
    }

    /// <summary>
    /// Soft album-art colored ambient halo painted above the backdrop and below all content,
    /// so titles, controls and the progress bar keep their contrast. Enabled only while a
    /// track is active (<see cref="MusicModel.AmbientGlow"/>); hidden otherwise.
    /// </summary>
    private void PaintAmbientGlow(
        DrawingContext context, Rect rect, DiscreteSize size, VisualMode mode, bool isDark,
        bool hasTrack, bool isFullBleedSmall)
    {
        if (!model.AmbientGlow || !hasTrack) return;

        var primary = LiftColor(artDominant, 0.18);
        var secondary = LiftColor(artSecondary, 0.12);

        bool dynamicBackdrop = mode == VisualMode.FullColor
            && !isDark
            && !isFullBleedSmall
            && !string.Equals(model.ThemeStyle, "Minimal", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(model.ThemeStyle, "AppleRed", StringComparison.OrdinalIgnoreCase);

        // Glass surfaces and solid plates need slightly more alpha to read at all; the
        // full-bleed cover already carries the artwork so its halo stays a faint wash.
        double strength;
        if (isFullBleedSmall)
            strength = 0.18;
        else if (mode == VisualMode.FullColor)
            strength = dynamicBackdrop ? 0.30 : isDark ? 0.42 : 0.30;
        else if (mode == VisualMode.Tinted)
            strength = 0.26;
        else
            strength = 0.32;

        Point primaryCenter;
        Point secondaryCenter;
        double radiusX;
        double radiusY;

        switch (size)
        {
            case DiscreteSize.Small2x2:
                if (isFullBleedSmall)
                {
                    primaryCenter = new Point(0.28, 0.28);
                    secondaryCenter = new Point(0.80, 0.66);
                }
                else
                {
                    double pad = Math.Clamp(rect.Width * 0.085, 12, 16);
                    double artSize = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.42, 54, 78);
                    primaryCenter = new Point(
                        Math.Clamp((pad + artSize * 0.5) / rect.Width, 0.1, 0.9),
                        Math.Clamp((pad + artSize * 0.5) / rect.Height, 0.1, 0.9));
                    secondaryCenter = new Point(0.84, 0.84);
                }
                radiusX = 0.78;
                radiusY = 0.78;
                break;

            case DiscreteSize.Medium4x2:
                // Album cover sits in the left square of the 4×2 card.
                primaryCenter = new Point(0.27, 0.50);
                secondaryCenter = new Point(0.86, 0.80);
                radiusX = 0.68;
                radiusY = 0.94;
                break;

            default:
                // Large 4×4: large centered cover in the upper-middle of the card.
                primaryCenter = new Point(0.50, 0.36);
                secondaryCenter = new Point(0.84, 0.88);
                radiusX = 0.72;
                radiusY = 0.62;
                break;
        }

        DrawGlowBlob(context, rect, primaryCenter, radiusX, radiusY, primary, strength);
        DrawGlowBlob(context, rect, secondaryCenter, radiusX * 0.9, radiusY * 0.9, secondary, strength * 0.8);
    }

    private static void DrawGlowBlob(
        DrawingContext context, Rect rect, Point center, double radiusX, double radiusY, Color color, double strength)
    {
        if (strength <= 0.001) return;

        var origin = new RelativePoint(center.X, center.Y, RelativeUnit.Relative);
        var brush = new RadialGradientBrush
        {
            Center = origin,
            GradientOrigin = origin,
            RadiusX = new RelativeScalar(radiusX, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(radiusY, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(WidgetHelper.WithAlpha(color, strength), 0.0),
                new GradientStop(WidgetHelper.WithAlpha(color, strength * 0.55), 0.45),
                new GradientStop(WidgetHelper.WithAlpha(color, 0.0), 1.0),
            ],
        };
        context.FillRectangle(brush, rect);
    }

    private static Color LiftColor(Color color, double amount)
    {
        byte Lift(byte channel) =>
            (byte)Math.Clamp((int)Math.Round(channel + (255 - channel) * amount), 0, 255);
        return Color.FromRgb(Lift(color.R), Lift(color.G), Lift(color.B));
    }

    private void RenderSmall2x2(
        DrawingContext context, double w, double h,
        string title, string artist, Bitmap? effectiveArt, bool isDark, bool isFullBleed,
        Color inkPrimary, Color inkSecondary, Color pillBg, Color pillHoverBg, Color badgeAccent)
    {
        double pad = Math.Clamp(w * 0.085, 12, 16);

        // Top-right Apple Music badge
        double badgeSize = Math.Clamp(w * 0.145, 22, 28);
        var badgeRect = new Rect(w - pad - badgeSize, pad, badgeSize, badgeSize);
        DrawAppleMusicBadge(context, badgeRect, isFullBleed ? Color.FromArgb(90, 0, 0, 0) : pillBg, badgeAccent);

        // If idle or not full-bleed, draw centered compact album art / music emblem
        if (!isFullBleed)
        {
            double artSize = Math.Clamp(Math.Min(w, h) * 0.42, 54, 78);
            var artRect = new Rect(pad, pad, artSize, artSize);
            DrawAlbumArtCard(context, artRect, 12, effectiveArt, isDark);
        }

        // Bottom-right floating Play/Pause pill
        double btnSize = Math.Clamp(w * 0.18, 28, 34);
        playPauseHit = new Rect(w - pad - btnSize, h - pad - btnSize, btnSize, btnSize);
        DrawCircleTransportButton(context, playPauseHit, currentTrack.IsPlaying ? PauseGeo : PlayGeo,
            hoveredControl == "play" ? pillHoverBg : pillBg, inkPrimary, iconScale: 0.48);

        // Bottom-left Title & Artist
        double textMaxW = Math.Max(40, playPauseHit.X - pad - 8);
        double artistY = h - pad - 15;
        double titleY = artistY - 19;

        DrawText(context, title, new Point(pad, titleY), textMaxW, 14.0, FontWeight.SemiBold, inkPrimary);
        DrawText(context, artist, new Point(pad, artistY), textMaxW, 11.5, FontWeight.Medium, inkSecondary);
    }

    private void RenderMedium4x2(
        DrawingContext context, double w, double h,
        string title, string artist, bool hasTrack, Bitmap? effectiveArt, bool isDark,
        Color inkPrimary, Color inkSecondary, Color pillBg, Color pillHoverBg, Color badgeAccent)
    {
        double pad = Math.Clamp(h * 0.095, 13, 18);
        double artSize = Math.Max(64, h - pad * 2);
        var artRect = new Rect(pad, pad, artSize, artSize);
        DrawAlbumArtCard(context, artRect, Math.Clamp(artSize * 0.13, 10, 18), effectiveArt, isDark);

        double rightX = artRect.Right + Math.Clamp(w * 0.04, 12, 18);
        double rightW = Math.Max(60, w - rightX - pad);

        // Top-right Apple Music badge
        double badgeSize = 22;
        var badgeRect = new Rect(w - pad - badgeSize, pad, badgeSize, badgeSize);
        DrawAppleMusicBadge(context, badgeRect, pillBg, badgeAccent);

        double titleY;
        if (model.ShowPlayerBadge && hasTrack)
        {
            string sourceLabel = GetPlayerDisplayLabel();
            DrawSourcePill(context, new Point(rightX, pad + 1), Math.Max(40, badgeRect.X - rightX - 8), sourceLabel, pillBg, inkPrimary);
            titleY = pad + 26;
        }
        else
        {
            titleY = pad + 4;
        }

        // Track title + artist
        double titleMaxW = titleY < pad + 22 ? Math.Max(40, badgeRect.X - rightX - 8) : rightW;
        DrawText(context, title, new Point(rightX, titleY), titleMaxW, 16.0, FontWeight.Bold, inkPrimary);
        DrawText(context, artist, new Point(rightX, titleY + 21), rightW, 12.5, FontWeight.Medium, inkSecondary);

        // Transport controls at bottom
        double btnSize = Math.Clamp(h * 0.21, 30, 38);
        double smallBtn = btnSize * 0.82;
        double controlsY = h - pad - btnSize;
        double centerX = rightX + rightW * 0.5;
        double gap = Math.Clamp(rightW * 0.08, 12, 22);

        playPauseHit = new Rect(centerX - btnSize * 0.5, controlsY, btnSize, btnSize);
        prevHit = new Rect(playPauseHit.X - gap - smallBtn, controlsY + (btnSize - smallBtn) * 0.5, smallBtn, smallBtn);
        nextHit = new Rect(playPauseHit.Right + gap, controlsY + (btnSize - smallBtn) * 0.5, smallBtn, smallBtn);

        DrawCircleTransportButton(context, prevHit, PrevGeo,
            hoveredControl == "prev" ? pillHoverBg : Colors.Transparent, inkPrimary, iconScale: 0.56);
        DrawCircleTransportButton(context, playPauseHit, currentTrack.IsPlaying ? PauseGeo : PlayGeo,
            hoveredControl == "play" ? pillHoverBg : pillBg, inkPrimary, iconScale: 0.48);
        DrawCircleTransportButton(context, nextHit, NextGeo,
            hoveredControl == "next" ? pillHoverBg : Colors.Transparent, inkPrimary, iconScale: 0.56);

        // Interactive progress bar above controls
        if (model.ShowProgressBar)
        {
            double barY = controlsY - 14;
            if (barY > titleY + 40)
            {
                DrawProgressBar(context, new Rect(rightX, barY, rightW, 4), inkPrimary, inkSecondary, showTimestamps: false);
            }
        }
    }

    private void RenderLarge4x4(
        DrawingContext context, double w, double h,
        string title, string artist, bool hasTrack, Bitmap? effectiveArt, bool isDark,
        Color inkPrimary, Color inkSecondary, Color pillBg, Color pillHoverBg, Color badgeAccent)
    {
        double pad = Math.Clamp(w * 0.06, 18, 24);

        // Top-right Apple Music badge
        double badgeSize = 26;
        var badgeRect = new Rect(w - pad - badgeSize, pad, badgeSize, badgeSize);
        DrawAppleMusicBadge(context, badgeRect, pillBg, badgeAccent);

        double coverAreaTop;
        if (model.ShowPlayerBadge && hasTrack)
        {
            string sourceLabel = GetPlayerDisplayLabel();
            DrawSourcePill(context, new Point(pad, pad + 2), Math.Max(60, badgeRect.X - pad - 10), sourceLabel, pillBg, inkPrimary);
            coverAreaTop = pad + 34;
        }
        else
        {
            coverAreaTop = pad + 10;
        }

        // Large centered rounded-square album cover
        double bottomReserve = 148;
        double artSize = Math.Clamp(Math.Min(w - pad * 2, h - coverAreaTop - bottomReserve), 96, 224);
        var artRect = new Rect((w - artSize) * 0.5, coverAreaTop, artSize, artSize);
        DrawAlbumArtCard(context, artRect, Math.Clamp(artSize * 0.11, 14, 22), effectiveArt, isDark);

        // Title & Artist
        double infoY = artRect.Bottom + 16;
        double contentW = w - pad * 2;
        DrawText(context, title, new Point(pad, infoY), contentW, 18.0, FontWeight.Bold, inkPrimary);
        DrawText(context, artist, new Point(pad, infoY + 24), contentW, 13.5, FontWeight.Medium, inkSecondary);

        // Progress bar + timestamps
        double barY = infoY + 52;
        if (model.ShowProgressBar)
        {
            DrawProgressBar(context, new Rect(pad, barY, contentW, 5), inkPrimary, inkSecondary, showTimestamps: true);
        }

        // Prominent iOS transport buttons
        double playBtn = 48;
        double sideBtn = 38;
        double controlsY = h - pad - playBtn;
        double cx = w * 0.5;
        double gap = 28;

        playPauseHit = new Rect(cx - playBtn * 0.5, controlsY, playBtn, playBtn);
        prevHit = new Rect(playPauseHit.X - gap - sideBtn, controlsY + (playBtn - sideBtn) * 0.5, sideBtn, sideBtn);
        nextHit = new Rect(playPauseHit.Right + gap, controlsY + (playBtn - sideBtn) * 0.5, sideBtn, sideBtn);

        DrawCircleTransportButton(context, prevHit, PrevGeo,
            hoveredControl == "prev" ? pillHoverBg : Colors.Transparent, inkPrimary, iconScale: 0.58);
        DrawCircleTransportButton(context, playPauseHit, currentTrack.IsPlaying ? PauseGeo : PlayGeo,
            hoveredControl == "play" ? pillHoverBg : pillBg, inkPrimary, iconScale: 0.46);
        DrawCircleTransportButton(context, nextHit, NextGeo,
            hoveredControl == "next" ? pillHoverBg : Colors.Transparent, inkPrimary, iconScale: 0.58);
    }

    private void DrawAlbumArtCard(DrawingContext context, Rect rect, double radius, Bitmap? effectiveArt, bool isDark)
    {
        if (effectiveArt != null)
        {
            DrawAspectFillBitmap(context, effectiveArt, rect, radius);
            var rimGeo = WidgetHelper.CreateContinuousSquircle(rect, radius, 0.6);
            context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), 0.75), rimGeo);
        }
        else
        {
            var mode = WidgetHelper.ResolveVisualMode(this);
            var tileGeo = WidgetHelper.CreateContinuousSquircle(rect, radius, 0.6);

            if (mode == VisualMode.FullColor)
            {
                var tileBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.0, 0.0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.0, 1.0, RelativeUnit.Relative),
                    GradientStops = isDark
                        ? [
                            new GradientStop(Color.Parse("#2C2C2E"), 0.0),
                            new GradientStop(Color.Parse("#222224"), 1.0),
                          ]
                        : [
                            new GradientStop(Color.Parse("#FFFFFF"), 0.0),
                            new GradientStop(Color.Parse("#F2F2F7"), 1.0),
                          ]
                };
                var borderColor = isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
                context.DrawGeometry(tileBrush, new Pen(new SolidColorBrush(borderColor), 0.75), tileGeo);

                double iconSize = rect.Width * 0.50;
                DrawVectorIcon(context, AppleMusicNoteGeo,
                    new Rect(rect.X + (rect.Width - iconSize) * 0.5, rect.Y + (rect.Height - iconSize) * 0.5, iconSize, iconSize),
                    AppleMusicRed);
            }
            else
            {
                // Monochrome translucent glass placeholder tile in Clear/Tinted modes
                var fg = mode == VisualMode.Tinted
                    ? WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White)
                    : Colors.White;
                context.DrawGeometry(
                    new SolidColorBrush(WidgetHelper.WithAlpha(fg, 0.16)),
                    new Pen(new SolidColorBrush(WidgetHelper.WithAlpha(fg, 0.24)), 0.75),
                    tileGeo);

                double iconSize = rect.Width * 0.48;
                DrawVectorIcon(context, AppleMusicNoteGeo,
                    new Rect(rect.X + (rect.Width - iconSize) * 0.5, rect.Y + (rect.Height - iconSize) * 0.5, iconSize, iconSize),
                    fg);
            }
        }
    }

    private static void DrawAspectFillBitmap(DrawingContext context, Bitmap bmp, Rect dest, double radius)
    {
        var px = bmp.PixelSize;
        if (px.Width <= 0 || px.Height <= 0) return;

        double srcAspect = (double)px.Width / px.Height;
        double dstAspect = dest.Width / dest.Height;
        Rect srcRect;
        if (srcAspect > dstAspect)
        {
            double cropW = px.Height * dstAspect;
            srcRect = new Rect((px.Width - cropW) * 0.5, 0, cropW, px.Height);
        }
        else
        {
            double cropH = px.Width / dstAspect;
            srcRect = new Rect(0, (px.Height - cropH) * 0.5, px.Width, cropH);
        }

        if (radius > 0.5)
        {
            var clipGeo = WidgetHelper.CreateContinuousSquircle(dest, radius, 0.6);
            using (context.PushGeometryClip(clipGeo))
            {
                context.DrawImage(bmp, srcRect, dest);
            }
        }
        else
        {
            context.DrawImage(bmp, srcRect, dest);
        }
    }

    private static void DrawAppleMusicBadge(DrawingContext context, Rect rect, Color bg, Color iconColor)
    {
        var geo = WidgetHelper.CreateContinuousSquircle(rect, rect.Width * 0.30, 0.6);
        context.DrawGeometry(new SolidColorBrush(bg), null, geo);
        double pad = rect.Width * 0.22;
        DrawVectorIcon(context, AppleMusicNoteGeo,
            new Rect(rect.X + pad, rect.Y + pad, rect.Width - pad * 2, rect.Height - pad * 2),
            iconColor);
    }

    private static void DrawSourcePill(DrawingContext context, Point origin, double maxW, string text, Color bg, Color fg)
    {
        var ft = CreateText(text, 10.5, FontWeight.SemiBold, fg, Math.Max(20, maxW - 16));
        double pillW = Math.Min(maxW, ft.Width + 16);
        double pillH = 20;
        var rect = new Rect(origin.X, origin.Y, pillW, pillH);
        var geo = WidgetHelper.CreateContinuousSquircle(rect, pillH * 0.5, 0.6);
        context.DrawGeometry(new SolidColorBrush(bg), null, geo);
        context.DrawText(ft, new Point(origin.X + 8, origin.Y + (pillH - ft.Height) * 0.5));
    }

    private void DrawProgressBar(DrawingContext context, Rect barRect, Color inkPrimary, Color inkSecondary, bool showTimestamps)
    {
        progressBarHit = new Rect(barRect.X, barRect.Y - 6, barRect.Width, barRect.Height + 12);
        var pos = GetInterpolatedPosition();
        double ratio = displayDuration > TimeSpan.Zero
            ? Math.Clamp(pos.TotalSeconds / displayDuration.TotalSeconds, 0.0, 1.0)
            : 0.0;

        double r = barRect.Height * 0.5;
        var trackGeo = WidgetHelper.CreateContinuousSquircle(barRect, r, 0.5);
        context.DrawGeometry(new SolidColorBrush(WidgetHelper.WithAlpha(inkPrimary, 0.25)), null, trackGeo);

        double fillW = barRect.Width * ratio;
        if (fillW > 1.5)
        {
            var fillRect = new Rect(barRect.X, barRect.Y, Math.Max(barRect.Height, fillW), barRect.Height);
            var fillGeo = WidgetHelper.CreateContinuousSquircle(fillRect, r, 0.5);
            context.DrawGeometry(new SolidColorBrush(WidgetHelper.WithAlpha(inkPrimary, 0.92)), null, fillGeo);
        }

        if (showTimestamps)
        {
            string leftStr = FormatDuration(pos);
            string rightStr = displayDuration > TimeSpan.Zero
                ? "-" + FormatDuration(displayDuration - pos)
                : "--:--";

            var leftFt = CreateText(leftStr, 10.5, FontWeight.Medium, inkSecondary, 60);
            var rightFt = CreateText(rightStr, 10.5, FontWeight.Medium, inkSecondary, 60);
            double ty = barRect.Bottom + 5;
            context.DrawText(leftFt, new Point(barRect.X, ty));
            context.DrawText(rightFt, new Point(barRect.Right - rightFt.Width, ty));
        }
    }

    private static void DrawCircleTransportButton(
        DrawingContext context, Rect rect, StreamGeometry iconGeo,
        Color bg, Color fg, double iconScale)
    {
        if (bg.A > 0)
        {
            var center = rect.Center;
            context.DrawEllipse(new SolidColorBrush(bg), null, center, rect.Width * 0.5, rect.Height * 0.5);
        }
        double iconW = rect.Width * iconScale;
        var iconRect = new Rect(rect.X + (rect.Width - iconW) * 0.5, rect.Y + (rect.Height - iconW) * 0.5, iconW, iconW);
        DrawVectorIcon(context, iconGeo, iconRect, fg);
    }

    private static void DrawVectorIcon(DrawingContext context, StreamGeometry geo, Rect dest, Color color)
    {
        double scale = Math.Min(dest.Width, dest.Height) / 24.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dest.X, dest.Y)))
        {
            context.DrawGeometry(new SolidColorBrush(color), null, geo);
        }
    }

    private static void DrawText(DrawingContext context, string text, Point origin, double maxWidth, double size, FontWeight weight, Color color)
    {
        var ft = CreateText(text, size, weight, color, maxWidth);
        context.DrawText(ft, origin);
    }

    private static FormattedText CreateText(string text, double size, FontWeight weight, Color color, double maxWidth)
    {
        var ft = new FormattedText(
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
        return ft;
    }

    private string GetPlayerDisplayLabel()
    {
        if (!string.IsNullOrWhiteSpace(currentTrack.PlayerName))
            return currentTrack.PlayerName;
        if (!string.IsNullOrWhiteSpace(currentTrack.SourceAppId))
        {
            var id = currentTrack.SourceAppId;
            if (id.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)) return "Apple Music";
            if (id.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
            if (id.Contains("CloudMusic", StringComparison.OrdinalIgnoreCase)) return "网易云音乐";
            if (id.Contains("QQMusic", StringComparison.OrdinalIgnoreCase)) return "QQ 音乐";
            if (id.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Edge";
            if (id.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        }
        return "Apple Music";
    }

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    protected override void OnDispose()
    {
        tickTimer.Stop();
        mediaService.TrackChanged -= OnTrackChanged;
        mediaService.TimelineChanged -= OnTimelineChanged;
        mediaService.Dispose();
        albumBitmap?.Dispose();
        albumBitmap = null;
        defaultCoverBitmap?.Dispose();
        defaultCoverBitmap = null;
    }
}
