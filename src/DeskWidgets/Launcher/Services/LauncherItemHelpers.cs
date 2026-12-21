using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskCanvas.UI.Animation;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Folders.Services;

/// <summary>
/// Helpers for the items a <c>FolderView</c> / <c>BigFolderView</c> can hold: local files and
/// folders as before, plus web links (<c>http://</c> / <c>https://</c>) stored in the same
/// <c>Items</c> list, with optional custom display names from <c>CustomNames</c>.
/// </summary>
public static class WebItemHelper
{
    private static readonly ConcurrentDictionary<string, Bitmap?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> FetchRequested = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is an http/https web link rather than a local path.</summary>
    public static bool IsWebLink(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.TrimStart();
        return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Nice fallback display name for a web link: the host without a leading "www.".</summary>
    public static string? GetDisplayHost(string url)
    {
        try
        {
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                var host = uri.Host;
                if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4)
                    host = host[4..];
                return host;
            }
        }
        catch
        {
            // Not a parseable URI: fall through to the raw text.
        }
        return null;
    }

    /// <summary>
    /// Looks up a non-empty custom display name for <paramref name="path"/>: exact key first,
    /// then the trimmed key, then a trimmed case-insensitive match.
    /// </summary>
    public static bool TryGetCustomName(Dictionary<string, string>? customNames, string path, out string name)
    {
        name = string.Empty;
        if (customNames == null || customNames.Count == 0 || string.IsNullOrEmpty(path)) return false;

        if (customNames.TryGetValue(path, out var found) && !string.IsNullOrWhiteSpace(found))
        {
            name = found.Trim();
            return true;
        }

        var trimmed = path.Trim();
        if (!string.Equals(trimmed, path, StringComparison.Ordinal)
            && customNames.TryGetValue(trimmed, out found) && !string.IsNullOrWhiteSpace(found))
        {
            name = found.Trim();
            return true;
        }

        foreach (var kv in customNames)
        {
            if (string.Equals(kv.Key?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(kv.Value))
            {
                name = kv.Value.Trim();
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Builds the icon control for a web link: the cached favicon when one exists, otherwise a
    /// built-in gradient link badge. When no favicon is cached a background fetch is started once
    /// per URL; <paramref name="onFaviconReady"/> runs on the UI thread when one arrives so the
    /// caller can rebuild and swap the badge for the real favicon.
    /// </summary>
    public static Control CreateLinkIcon(string url, double size, Action? onFaviconReady = null)
    {
        size = Math.Max(8, size);
        var bmp = TryGetCachedFavicon(url);
        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            return img;
        }

        if (onFaviconReady != null)
            RequestFavicon(url, onFaviconReady);

        return CreateFallbackBadge(size);
    }

    private static Bitmap? TryGetCachedFavicon(string url)
    {
        if (IconCache.TryGetValue(url, out var cached)) return cached;

        Bitmap? bmp = null;
        try
        {
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                var folder = LinkIconService.IconFolder;
                if (Directory.Exists(folder))
                {
                    // Same file naming LinkIconService.FetchFaviconAsync uses: fav_{host}_{hash}{ext}
                    var pattern = $"fav_{SanitizeFileName(uri.Host)}_*";
                    var match = Directory.EnumerateFiles(folder, pattern).FirstOrDefault();
                    if (match != null)
                        bmp = LinkIconService.LoadIcon(match);
                }
            }
        }
        catch
        {
            bmp = null;
        }

        IconCache[url] = bmp;
        return bmp;
    }

    private static void RequestFavicon(string url, Action onFaviconReady)
    {
        if (!FetchRequested.TryAdd(url, 0)) return;

        _ = Task.Run(async () =>
        {
            string? file = null;
            try
            {
                file = await LinkIconService.FetchFaviconAsync(url).ConfigureAwait(false);
            }
            catch
            {
                file = null;
            }

            if (file == null)
            {
                IconCache[url] = null;
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                Bitmap? bmp = null;
                try { bmp = LinkIconService.LoadIcon(file); } catch { bmp = null; }
                IconCache[url] = bmp;
                if (bmp != null)
                {
                    try { onFaviconReady(); } catch { }
                }
            });
        });
    }

    private static string SanitizeFileName(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = input.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '_';
        }
        return new string(chars);
    }

    /// <summary>
    /// Built-in vector fallback for a web link without a favicon: a rounded blue-gradient badge
    /// carrying a white chain-link glyph. Rendered as a vector so it stays crisp at any icon size.
    /// </summary>
    private static Control CreateFallbackBadge(double size)
    {
        var stops = new GradientStops
        {
            new GradientStop(Color.Parse("#5B9BFF"), 0.0),
            new GradientStop(Color.Parse("#3B5BDB"), 1.0),
        };
        var background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = stops,
        };

        var glyph = new ShapePath
        {
            Data = Geometry.Parse(LinkGlyphData),
            Fill = Brushes.White,
            Stretch = Stretch.Uniform,
            Width = Math.Max(6, Math.Round(size * 0.56)),
            Height = Math.Max(6, Math.Round(size * 0.56)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.24)),
            Background = background,
            Child = glyph,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };
    }

    // Material "link" glyph on a 24×24 viewBox (two chain halves plus the connecting bar).
    private const string LinkGlyphData =
        "M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1z" +
        "M8 13h8v-2H8v2z" +
        "M17 7h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z";
}

/// <summary>
/// The smooth hover-zoom fill used by the launcher item tiles: a spring-eased
/// <see cref="ScaleTransform"/> about the control centre (render transform only, never layout).
/// </summary>
internal static class HoverZoomAnimator
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(180);

    /// <summary>Creates the resting (1×) scale transform for a control that will zoom on hover.</summary>
    public static ScaleTransform CreateTransform(Control control)
    {
        control.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        var transform = new ScaleTransform(1, 1);
        control.RenderTransform = transform;
        return transform;
    }

    /// <summary>Animates the control's hover scale to <paramref name="scale"/> (1.0 = resting).</summary>
    public static void AnimateScale(Control control, double scale)
    {
        control.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        if (control.RenderTransform is not ScaleTransform transform) return;

        transform.Transitions ??= new Transitions
        {
            new DoubleTransition
            {
                Property = ScaleTransform.ScaleXProperty,
                Duration = Duration,
                Easing = SpringMotion.CreateEasing(SpringMotion.Smooth),
            },
            new DoubleTransition
            {
                Property = ScaleTransform.ScaleYProperty,
                Duration = Duration,
                Easing = SpringMotion.CreateEasing(SpringMotion.Smooth),
            },
        };
        transform.ScaleX = scale;
        transform.ScaleY = scale;
    }
}
