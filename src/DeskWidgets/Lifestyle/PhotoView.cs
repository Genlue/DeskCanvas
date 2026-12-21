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

public sealed class PhotoView : FixedWidgetBase<PhotoModel>, IFramelessWidget
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp"
    };

    private const int MinSlideIntervalSeconds = 3;
    private const int MaxSlideIntervalSeconds = 86400;

    /// <summary>A slideshow entry: the file path plus its optional per-item crop/rotation settings.</summary>
    private sealed record PhotoEntry(string Path, PhotoItem? Item);

    private PhotoModel model => Model;
    private bool disposed => IsDisposed;
    private readonly DispatcherTimer slideTimer;
    private readonly List<PhotoEntry> photos = new();
    private int currentIndex;
    private string? loadedPath;
    private PhotoItem? loadedItem;
    private int loadedIndex;
    private Bitmap? currentBitmap;
    private int loadVersion;

    private DateTime lastClickUtc = DateTime.MinValue;
    private Point? lastDownPos;

    /// <summary>Frameless mode is user-toggled (<see cref="PhotoModel.IsFrameless"/>); the view then
    /// paints the photo directly on the desktop without a card plate, rim or rounded corners.</summary>
    public bool IsFrameless => model.IsFrameless;

    private bool IsFixedOrder => string.Equals(model.PlayOrder, "Fixed", StringComparison.OrdinalIgnoreCase);

    public PhotoView() : this(new PhotoModel(), null) { }

    public PhotoView(PhotoModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        slideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Clamp(Model.IntervalSeconds, MinSlideIntervalSeconds, MaxSlideIntervalSeconds))
        };
        slideTimer.Tick += (_, _) => AdvancePhoto();
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    protected override void OnAttached()
    {
        ReloadPhotoList();
        UpdateTimer();
    }

    protected override void OnActiveStateChanged(bool isActive) => UpdateTimer();

    protected override void OnModelUpdated(PhotoModel previous, PhotoModel current, WidgetLayout layout)
    {
        ReloadPhotoList();
        UpdateTimer();
        (TopLevel.GetTopLevel(this) as DeskCanvas.Views.Widget)?.RefreshFramelessState();
    }

    private void UpdateTimer()
    {
        // Fixed play order pins the chosen photo: no automatic slideshow, no click-to-next.
        var wanted = !IsFixedOrder && IsWidgetActive && model.IntervalSeconds > 0 && photos.Count > 1;
        if (wanted)
        {
            slideTimer.Interval = TimeSpan.FromSeconds(
                Math.Clamp(model.IntervalSeconds, MinSlideIntervalSeconds, MaxSlideIntervalSeconds));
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
        photos.Clear();

        if (model.Items is { Count: > 0 } items)
        {
            // Explicit list wins over folder/single-image sources: keep list order, each
            // item's crop/rotation settings, and only existing files are shown.
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Path)) continue;
                var path = item.Path.Trim();
                if (File.Exists(path))
                    photos.Add(new PhotoEntry(path, item));
            }

            if (photos.Count == 0)
            {
                currentIndex = 0;
                ClearBitmap();
                InvalidateVisual();
                return;
            }

            currentIndex = Math.Clamp(model.CurrentIndex, 0, photos.Count - 1);
            LoadBitmapAsync(photos[currentIndex]);
            return;
        }

        if (!string.IsNullOrWhiteSpace(model.FolderPath) && Directory.Exists(model.FolderPath))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(model.FolderPath, "*", SearchOption.TopDirectoryOnly))
                {
                    if (ImageExtensions.Contains(Path.GetExtension(file)))
                        photos.Add(new PhotoEntry(file, null));
                }
                photos.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
            }
            catch { }
        }

        if (photos.Count == 0 && !string.IsNullOrWhiteSpace(model.ImagePath) && File.Exists(model.ImagePath))
        {
            photos.Add(new PhotoEntry(model.ImagePath, null));
        }

        if (photos.Count == 0)
        {
            currentIndex = 0;
            ClearBitmap();
            InvalidateVisual();
            return;
        }

        currentIndex = Math.Clamp(currentIndex, 0, photos.Count - 1);
        LoadBitmapAsync(photos[currentIndex]);
    }

    private void AdvancePhoto()
    {
        if (IsFixedOrder || photos.Count <= 1) return;

        if (string.Equals(model.PlayOrder, "Random", StringComparison.OrdinalIgnoreCase))
        {
            var next = Random.Shared.Next(photos.Count);
            if (next == currentIndex)
                next = (next + 1) % photos.Count;
            currentIndex = next;
        }
        else
        {
            currentIndex = (currentIndex + 1) % photos.Count;
        }

        LoadBitmapAsync(photos[currentIndex]);
    }

    private void LoadBitmapAsync(PhotoEntry entry)
    {
        var path = entry.Path;
        var requestIndex = currentIndex;

        // Same file already decoded (e.g. only crop/caption settings changed): refresh the
        // metadata bound to it instead of re-decoding the bitmap.
        if (string.Equals(path, loadedPath, StringComparison.OrdinalIgnoreCase) && currentBitmap != null)
        {
            if (!ReferenceEquals(loadedItem, entry.Item) || loadedIndex != requestIndex)
            {
                loadedItem = entry.Item;
                loadedIndex = requestIndex;
                InvalidateVisual();
            }
            return;
        }

        var item = entry.Item;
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
                loadedItem = decoded != null ? item : null;
                loadedIndex = requestIndex;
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
        loadedItem = null;
        loadedIndex = 0;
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

        if (model.ClickToNext && !IsFixedOrder && photos.Count > 1)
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
        var frameless = model.IsFrameless;
        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var radius = frameless
            ? 0.0
            : model.CornerRadius > 0
                ? Math.Clamp(model.CornerRadius, 0.0, 48.0)
                : WidgetHelper.ResolveCardCornerRadius(this, 24.0);

        // Frameless: no card plate, border or rounded corners — the photo floats directly on
        // the desktop, clipped only to the control bounds. Otherwise clip to the card radius.
        using var clip = frameless
            ? context.PushClip(rect)
            : context.PushClip(new RoundedRect(rect, radius));

        if (!frameless)
        {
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
        }

        if (currentBitmap != null)
        {
            DrawPhoto(context, currentBitmap, rect);

            if (!frameless && mode == VisualMode.Tinted)
            {
                var tint = WidgetHelper.ResolveTintColor(this, Colors.White);
                context.FillRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(tint, 0.14)), rect);
            }

            if (model.ShowCaption)
            {
                var title = ResolveCaptionTitle();
                if (!string.IsNullOrEmpty(title))
                    DrawCaption(context, rect, title, loadedIndex, photos.Count);
            }
        }
        else
        {
            DrawEmptyGlyph(context, rect, mode, isDark);
        }

        if (!frameless)
        {
            // Subtle inner rim
            var borderColor = mode == VisualMode.ClearDimmed
                ? Color.FromArgb(45, 255, 255, 255)
                : isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
            context.DrawRectangle(null, new Pen(new SolidColorBrush(borderColor), 1.0),
                new RoundedRect(rect.Deflate(0.5), Math.Max(0, radius - 0.5)));
        }
    }

    private string ResolveCaptionTitle()
    {
        if (loadedItem != null && !string.IsNullOrWhiteSpace(loadedItem.Name))
            return loadedItem.Name.Trim();
        if (!string.IsNullOrWhiteSpace(loadedPath))
            return Path.GetFileNameWithoutExtension(loadedPath);
        return string.Empty;
    }

    private void DrawPhoto(DrawingContext context, Bitmap bmp, Rect dest)
    {
        if (string.Equals(model.FitMode, "Fit", StringComparison.OrdinalIgnoreCase))
        {
            DrawFitPhoto(context, bmp, dest);
        }
        else if (string.Equals(model.FitMode, "CustomCrop", StringComparison.OrdinalIgnoreCase))
        {
            DrawCustomCropPhoto(context, bmp, dest, loadedItem);
        }
        else
        {
            DrawFillPhoto(context, bmp, dest);
        }
    }

    private static void DrawFitPhoto(DrawingContext context, Bitmap bmp, Rect dest)
    {
        var bw = (double)bmp.PixelSize.Width;
        var bh = (double)bmp.PixelSize.Height;
        if (bw <= 0 || bh <= 0) return;

        var scale = Math.Min(dest.Width / bw, dest.Height / bh);
        var w = bw * scale;
        var h = bh * scale;
        var target = new Rect((dest.Width - w) * 0.5, (dest.Height - h) * 0.5, w, h);
        context.DrawImage(bmp, new Rect(0, 0, bw, bh), target);
    }

    private static void DrawFillPhoto(DrawingContext context, Bitmap bmp, Rect dest)
    {
        var bw = (double)bmp.PixelSize.Width;
        var bh = (double)bmp.PixelSize.Height;
        if (bw <= 0 || bh <= 0) return;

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

    /// <summary>
    /// Manual crop: cover-fit the (possibly rotated) picture to <paramref name="dest"/>, then
    /// zoom the source window (1–3×) and pan it with CropX/CropY over the movable range.
    /// Rotation (0/90/180/270, clockwise) is applied about the card centre, so 90°/270° work in
    /// swapped dimensions while the result still fills the card edge to edge.
    /// </summary>
    private static void DrawCustomCropPhoto(DrawingContext context, Bitmap bmp, Rect dest, PhotoItem? item)
    {
        var bw = (double)bmp.PixelSize.Width;
        var bh = (double)bmp.PixelSize.Height;
        if (bw <= 0 || bh <= 0 || dest.Width <= 0 || dest.Height <= 0) return;

        var zoom = item != null && double.IsFinite(item.Zoom) ? Math.Clamp(item.Zoom, 1.0, 3.0) : 1.0;
        var cropX = item != null && double.IsFinite(item.CropX) ? Math.Clamp(item.CropX, 0.0, 1.0) : 0.5;
        var cropY = item != null && double.IsFinite(item.CropY) ? Math.Clamp(item.CropY, 0.0, 1.0) : 0.5;
        var angle = NormalizeRotation(item?.RotateAngle ?? 0);

        // Work in the coordinate space of the already-rotated picture.
        var swapped = angle is 90 or 270;
        var rw = swapped ? bh : bw;
        var rh = swapped ? bw : bh;

        var destAspect = dest.Width / dest.Height;
        double baseW, baseH;
        if (destAspect > rw / rh)
        {
            baseW = rw;
            baseH = rw / destAspect;
        }
        else
        {
            baseH = rh;
            baseW = rh * destAspect;
        }

        var cropW = Math.Clamp(baseW / zoom, 0.001, rw);
        var cropH = Math.Clamp(baseH / zoom, 0.001, rh);
        var maxU = Math.Max(0, rw - cropW);
        var maxV = Math.Max(0, rh - cropH);
        var u0 = cropX * maxU; // 0 = leftmost, 0.5 = centred, 1 = rightmost
        var v0 = cropY * maxV; // 0 = top, 0.5 = centred, 1 = bottom

        // Map the crop window from rotated-picture space back to the bitmap's source rect.
        Rect src;
        switch (angle)
        {
            case 90:
                src = new Rect(v0, bh - u0 - cropW, cropH, cropW);
                break;
            case 180:
                src = new Rect(bw - u0 - cropW, bh - v0 - cropH, cropW, cropH);
                break;
            case 270:
                src = new Rect(bw - v0 - cropH, u0, cropH, cropW);
                break;
            default:
                src = new Rect(u0, v0, cropW, cropH);
                break;
        }
        src = ClampSourceRect(src, bw, bh);
        if (src.Width <= 0 || src.Height <= 0) return;

        if (angle == 0)
        {
            context.DrawImage(bmp, src, dest);
            return;
        }

        var center = new Point(dest.X + dest.Width * 0.5, dest.Y + dest.Height * 0.5);
        // Pre-rotation destination: 90°/270° draw into the card rectangle turned on its side so
        // rotating the context about the card centre maps it back onto the card exactly.
        var drawRect = swapped
            ? new Rect(center.X - dest.Height * 0.5, center.Y - dest.Width * 0.5, dest.Height, dest.Width)
            : dest;
        var matrix = Matrix.CreateTranslation(-center.X, -center.Y)
            * Matrix.CreateRotation(angle * Math.PI / 180.0)
            * Matrix.CreateTranslation(center.X, center.Y);
        using (context.PushTransform(matrix))
        {
            context.DrawImage(bmp, src, drawRect);
        }
    }

    private static int NormalizeRotation(int angle)
    {
        var norm = ((angle % 360) + 360) % 360;
        return norm switch
        {
            >= 45 and < 135 => 90,
            >= 135 and < 225 => 180,
            >= 225 and < 315 => 270,
            _ => 0,
        };
    }

    private static Rect ClampSourceRect(Rect src, double bw, double bh)
    {
        var x = Math.Clamp(src.X, 0, bw);
        var y = Math.Clamp(src.Y, 0, bh);
        var right = Math.Clamp(src.Right, 0, bw);
        var bottom = Math.Clamp(src.Bottom, 0, bh);
        return new Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    private void DrawCaption(DrawingContext context, Rect rect, string title, int index, int count)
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
        var position = count > 1 ? $"{Math.Clamp(index, 0, count - 1) + 1}/{count}" : string.Empty;
        var caption = string.IsNullOrEmpty(position) ? title : $"{title} · {position}";

        var captionFt = new FormattedText(
            caption,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            12.5,
            Brushes.White)
        {
            MaxTextWidth = Math.Max(20, rect.Width - pad * 2),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(captionFt, new Point(pad, rect.Height - pad - captionFt.Height));
    }

    private void DrawEmptyGlyph(DrawingContext context, Rect rect, VisualMode mode, bool isDark)
    {
        var ink = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.WithAlpha(WidgetHelper.ResolveMonoColor(this, Colors.White), 0.65),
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

    protected override void OnDispose()
    {
        slideTimer.Stop();
        ClearBitmap();
    }
}
