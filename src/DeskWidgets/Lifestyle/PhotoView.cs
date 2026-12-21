using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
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

namespace DeskWidgets.Views;

public sealed class PhotoView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSuspendable, IWidgetSurfaceHints, IWidgetActivityConsumer, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
    ];

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp"
    };

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private PhotoModel model;
    private readonly IWidgetSession? session;
    private readonly DispatcherTimer slideTimer;
    private readonly List<string> photoPaths = new();
    private int currentIndex;
    private string? loadedPath;
    private Bitmap? currentBitmap;
    private int loadVersion;

    private DateTime lastClickUtc = DateTime.MinValue;
    private Point? lastDownPos;
    private bool renderActive;
    private bool isSuspended;
    private bool isAttached;
    private bool disposed;

    public PhotoView() : this(new PhotoModel(), null) { }

    public PhotoView(PhotoModel model, IWidgetSession? session = null)
    {
        this.model = model ?? new PhotoModel();
        this.session = session;
        renderActive = session?.Activity.RenderActive ?? true;

        slideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(this.model.IntervalSeconds, 3, 3600)) };
        slideTimer.Tick += (_, _) => AdvancePhoto();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);

        AttachedToVisualTree += (_, _) =>
        {
            isAttached = true;
            ReloadPhotoList();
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
                var updated = settings.Deserialize<PhotoModel>();
                if (updated != null)
                    model = updated;
            }
            catch { }
        }

        ReloadPhotoList();
        UpdateTimer();
        InvalidateVisual();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (session == null) return;
        renderActive = activity.RenderActive;
        UpdateTimer();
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
    }

    private void UpdateTimer()
    {
        var intervalSec = model.IntervalSeconds;
        var wanted = isAttached && !isSuspended && renderActive && !disposed && intervalSec > 0 && photoPaths.Count > 1;
        if (wanted)
        {
            slideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(intervalSec, 3, 3600));
            if (!slideTimer.IsEnabled)
                slideTimer.Start();
        }
        else if (slideTimer.IsEnabled)
        {
            slideTimer.Stop();
        }
    }

    private void ReloadPhotoList()
    {
        photoPaths.Clear();

        if (!string.IsNullOrWhiteSpace(model.FolderPath) && Directory.Exists(model.FolderPath))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(model.FolderPath, "*", SearchOption.TopDirectoryOnly))
                {
                    if (ImageExtensions.Contains(Path.GetExtension(file)))
                        photoPaths.Add(file);
                }
                photoPaths.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
        }

        if (photoPaths.Count == 0 && !string.IsNullOrWhiteSpace(model.ImagePath) && File.Exists(model.ImagePath))
        {
            photoPaths.Add(model.ImagePath);
        }

        if (photoPaths.Count == 0)
        {
            currentIndex = 0;
            ClearBitmap();
            InvalidateVisual();
            return;
        }

        currentIndex = Math.Clamp(currentIndex, 0, photoPaths.Count - 1);
        LoadBitmapAsync(photoPaths[currentIndex]);
    }

    private void AdvancePhoto()
    {
        if (photoPaths.Count <= 1) return;

        if (string.Equals(model.PlayOrder, "Random", StringComparison.OrdinalIgnoreCase))
        {
            var next = Random.Shared.Next(photoPaths.Count);
            if (next == currentIndex)
                next = (next + 1) % photoPaths.Count;
            currentIndex = next;
        }
        else
        {
            currentIndex = (currentIndex + 1) % photoPaths.Count;
        }

        LoadBitmapAsync(photoPaths[currentIndex]);
    }

    private void LoadBitmapAsync(string path)
    {
        if (string.Equals(path, loadedPath, StringComparison.OrdinalIgnoreCase) && currentBitmap != null)
            return;

        var version = Interlocked.Increment(ref loadVersion);
        _ = Task.Run(() =>
        {
            Bitmap? decoded = null;
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    decoded = Bitmap.DecodeToWidth(stream, 960, BitmapInterpolationMode.HighQuality);
                }
            }
            catch
            {
                decoded?.Dispose();
                decoded = null;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (disposed || version != loadVersion)
                {
                    decoded?.Dispose();
                    return;
                }

                currentBitmap?.Dispose();
                currentBitmap = decoded;
                loadedPath = decoded != null ? path : null;
                InvalidateVisual();
            }, DispatcherPriority.Background);
        });
    }

    private void ClearBitmap()
    {
        Interlocked.Increment(ref loadVersion);
        currentBitmap?.Dispose();
        currentBitmap = null;
        loadedPath = null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        lastDownPos = e.GetPosition(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (lastDownPos is not { } down) return;
        lastDownPos = null;

        var up = e.GetPosition(this);
        if (Math.Abs(up.X - down.X) > 8 || Math.Abs(up.Y - down.Y) > 8) return;

        var now = DateTime.UtcNow;
        var isDouble = (now - lastClickUtc).TotalMilliseconds <= 360;
        lastClickUtc = now;

        if (isDouble && model.DoubleClickToOpen && !string.IsNullOrEmpty(loadedPath) && File.Exists(loadedPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(loadedPath) { UseShellExecute = true });
            }
            catch { }
            e.Handled = true;
            return;
        }

        if (model.ClickToNext && photoPaths.Count > 1)
        {
            AdvancePhoto();
            if (slideTimer.IsEnabled)
            {
                slideTimer.Stop();
                slideTimer.Start();
            }
            e.Handled = true;
        }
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

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        // Base backdrop
        if (mode == VisualMode.FullColor)
        {
            var bg = isDark ? Color.Parse("#1C1C1E") : Color.Parse("#F2F2F7");
            context.FillRectangle(new SolidColorBrush(bg), rect);
        }
        else if (mode == VisualMode.Tinted)
        {
            var tintFill = WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Fill, Color.FromArgb(40, 255, 255, 255));
            context.FillRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(tintFill, 0.25)), rect);
        }

        if (currentBitmap != null)
        {
            DrawPhoto(context, currentBitmap, rect);

            if (mode == VisualMode.Tinted)
            {
                var tint = WidgetHelper.ResolveTintColor(this, Colors.White);
                context.FillRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(tint, 0.14)), rect);
            }

            if (model.ShowCaption && !string.IsNullOrEmpty(loadedPath))
            {
                DrawCaption(context, rect, Path.GetFileNameWithoutExtension(loadedPath));
            }
        }
        else
        {
            DrawEmptyGlyph(context, rect, mode, isDark);
        }

        // Subtle inner rim
        var borderColor = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(45, 255, 255, 255)
            : isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(borderColor), 1.0), new RoundedRect(rect.Deflate(0.5), Math.Max(0, radius - 0.5)));
    }

    private void DrawPhoto(DrawingContext context, Bitmap bmp, Rect dest)
    {
        var bw = (double)bmp.PixelSize.Width;
        var bh = (double)bmp.PixelSize.Height;
        if (bw <= 0 || bh <= 0) return;

        var isFit = string.Equals(model.FitMode, "Fit", StringComparison.OrdinalIgnoreCase);
        if (isFit)
        {
            var scale = Math.Min(dest.Width / bw, dest.Height / bh);
            var w = bw * scale;
            var h = bh * scale;
            var target = new Rect((dest.Width - w) * 0.5, (dest.Height - h) * 0.5, w, h);
            context.DrawImage(bmp, new Rect(0, 0, bw, bh), target);
        }
        else
        {
            var destAspect = dest.Width / dest.Height;
            var srcAspect = bw / bh;
            Rect srcRect;
            if (srcAspect > destAspect)
            {
                var cropW = bh * destAspect;
                srcRect = new Rect((bw - cropW) * 0.5, 0, cropW, bh);
            }
            else
            {
                var cropH = bw / destAspect;
                srcRect = new Rect(0, (bh - cropH) * 0.5, bw, cropH);
            }
            context.DrawImage(bmp, srcRect, dest);
        }
    }

    private void DrawCaption(DrawingContext context, Rect rect, string title)
    {
        var scrimHeight = Math.Min(56, rect.Height * 0.34);
        var scrimRect = new Rect(0, rect.Height - scrimHeight, rect.Width, scrimHeight);
        var scrimBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0),
                new GradientStop(Color.FromArgb(148, 0, 0, 0), 1.0),
            ]
        };
        context.FillRectangle(scrimBrush, scrimRect);

        var pad = 12.0;
        var countText = photoPaths.Count > 1 ? $"{currentIndex + 1}/{photoPaths.Count}" : string.Empty;
        double rightReserve = 0;

        if (!string.IsNullOrEmpty(countText))
        {
            var countFt = new FormattedText(
                countText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                11,
                new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));
            rightReserve = countFt.Width + 10;
            context.DrawText(countFt, new Point(rect.Width - pad - countFt.Width, rect.Height - pad - countFt.Height));
        }

        var maxTitleW = Math.Max(20, rect.Width - pad * 2 - rightReserve);
        var titleFt = new FormattedText(
            title,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            12.5,
            Brushes.White)
        {
            MaxTextWidth = maxTitleW,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(titleFt, new Point(pad, rect.Height - pad - titleFt.Height));
    }

    private void DrawEmptyGlyph(DrawingContext context, Rect rect, VisualMode mode, bool isDark)
    {
        var ink = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(165, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.WithAlpha(WidgetHelper.ResolveTintColor(this, Colors.White), 0.72),
            _ => isDark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(95, 60, 60, 67),
        };

        var cx = rect.Width * 0.5;
        var cy = rect.Height * 0.5;
        var s = Math.Min(rect.Width, rect.Height) * 0.24;
        var frame = new Rect(cx - s * 0.62, cy - s * 0.48, s * 1.24, s * 0.96);
        var pen = new Pen(new SolidColorBrush(ink), 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawRectangle(null, pen, new RoundedRect(frame, Math.Max(4, s * 0.16)));

        // Minimal mountain + sun stroke
        var sunRadius = Math.Max(2.2, s * 0.11);
        context.DrawEllipse(new SolidColorBrush(ink), null, new Point(frame.Left + frame.Width * 0.30, frame.Top + frame.Height * 0.34), sunRadius, sunRadius);

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(frame.Left + frame.Width * 0.14, frame.Bottom - frame.Height * 0.18), false);
            g.LineTo(new Point(frame.Left + frame.Width * 0.44, frame.Top + frame.Height * 0.54));
            g.LineTo(new Point(frame.Left + frame.Width * 0.62, frame.Bottom - frame.Height * 0.26));
            g.LineTo(new Point(frame.Left + frame.Width * 0.76, frame.Top + frame.Height * 0.44));
            g.LineTo(new Point(frame.Right - frame.Width * 0.12, frame.Bottom - frame.Height * 0.18));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geo);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        slideTimer.Stop();
        ClearBitmap();
    }
}
