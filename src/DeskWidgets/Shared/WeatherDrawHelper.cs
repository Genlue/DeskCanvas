using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DeskWidgets.Services;

namespace DeskWidgets.Helpers;

internal static class WeatherDrawHelper
{
    public static LinearGradientBrush BuildSkyBrush(WeatherGlyphKind glyph, bool isNight)
    {
        Color top, bottom;
        if (isNight)
        {
            top = Color.Parse("#262D47");
            bottom = Color.Parse("#363D59");
        }
        else if (glyph is WeatherGlyphKind.Sunny or WeatherGlyphKind.PartlyCloudy)
        {
            top = Color.Parse("#1F62AE");
            bottom = Color.Parse("#4B8FD3");
        }
        else if (glyph is WeatherGlyphKind.Rain or WeatherGlyphKind.Storm)
        {
            top = Color.Parse("#4B5768");
            bottom = Color.Parse("#3B4656");
        }
        else
        {
            top = Color.Parse("#6B7786");
            bottom = Color.Parse("#545F6E");
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(top, 0.0),
                new GradientStop(bottom, 1.0),
            ],
        };
    }

    public static LinearGradientBrush BuildMoonNightBrush() => new()
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse("#191D32"), 0.0),
            new GradientStop(Color.Parse("#252B46"), 1.0),
        ],
    };

    public static int WindKmhToBeaufort(double kmh)
    {
        if (kmh < 1) return 0;
        if (kmh < 6) return 1;
        if (kmh < 12) return 2;
        if (kmh < 20) return 3;
        if (kmh < 29) return 4;
        if (kmh < 39) return 5;
        if (kmh < 50) return 6;
        if (kmh < 62) return 7;
        if (kmh < 75) return 8;
        if (kmh < 89) return 9;
        if (kmh < 103) return 10;
        if (kmh < 118) return 11;
        return 12;
    }

    public static void DrawLocationArrow(DrawingContext ctx, Point origin, double size, IBrush brush)
    {
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            gc.BeginFigure(new Point(origin.X + size, origin.Y), true);
            gc.LineTo(new Point(origin.X, origin.Y + size * 0.46));
            gc.LineTo(new Point(origin.X + size * 0.48, origin.Y + size * 0.52));
            gc.LineTo(new Point(origin.X + size * 0.54, origin.Y + size));
            gc.EndFigure(true);
        }
        ctx.DrawGeometry(brush, null, g);
    }

    public static void DrawWeatherGlyph(
        DrawingContext ctx, WeatherGlyphKind glyph, Point center, double size,
        VisualMode mode, Color monoPrimary)
    {
        var full = mode == VisualMode.FullColor;
        var sunBrush = new SolidColorBrush(full ? Color.Parse("#FFCC00") : monoPrimary);
        var cloudBrush = new SolidColorBrush(full ? Colors.White : monoPrimary);
        var rainBrush = new SolidColorBrush(full ? Color.Parse("#7ED2FF") : WidgetHelper.WithAlpha(monoPrimary, 0.8));

        switch (glyph)
        {
            case WeatherGlyphKind.Sunny:
                DrawSun(ctx, center, size * 0.28, sunBrush);
                break;

            case WeatherGlyphKind.PartlyCloudy:
                DrawSun(ctx, new Point(center.X + size * 0.16, center.Y - size * 0.14), size * 0.20, sunBrush);
                DrawCloud(ctx, new Point(center.X - size * 0.04, center.Y + size * 0.10), size * 0.85, cloudBrush);
                break;

            case WeatherGlyphKind.Sunset:
            case WeatherGlyphKind.Sunrise:
                DrawHorizonSunIcon(ctx, center, size, glyph == WeatherGlyphKind.Sunrise, sunBrush, cloudBrush);
                break;

            case WeatherGlyphKind.Rain:
            case WeatherGlyphKind.Storm:
                DrawCloud(ctx, new Point(center.X, center.Y - size * 0.08), size * 0.84, cloudBrush);
                var dropPen = new Pen(rainBrush, 1.4, lineCap: PenLineCap.Round);
                for (var k = -1; k <= 1; k++)
                {
                    var dx = center.X + k * size * 0.18;
                    ctx.DrawLine(dropPen, new Point(dx, center.Y + size * 0.22), new Point(dx - 1.5, center.Y + size * 0.40));
                }
                break;

            default:
                DrawCloud(ctx, new Point(center.X, center.Y + size * 0.04), size * 0.90, cloudBrush);
                break;
        }
    }

    public static void DrawHorizonSunIcon(
        DrawingContext ctx, Point center, double size, bool isSunrise, IBrush sunBrush, IBrush lineBrush)
    {
        var r = size * 0.22;
        var horizonY = center.Y + size * 0.22;

        // Half-sun above horizon
        var halfSun = new StreamGeometry();
        using (var gc = halfSun.Open())
        {
            gc.BeginFigure(new Point(center.X - r, horizonY), true);
            gc.ArcTo(new Point(center.X + r, horizonY), new Size(r, r), 0, false, SweepDirection.Clockwise);
            gc.EndFigure(true);
        }
        ctx.DrawGeometry(sunBrush, null, halfSun);

        // Short rays
        var rayPen = new Pen(lineBrush, Math.Max(1.0, size * 0.075), lineCap: PenLineCap.Round);
        double[] angles = [-Math.PI * 0.78, -Math.PI * 0.22];
        foreach (var ang in angles)
        {
            ctx.DrawLine(rayPen,
                new Point(center.X + Math.Cos(ang) * (r * 1.45), horizonY + Math.Sin(ang) * (r * 1.45)),
                new Point(center.X + Math.Cos(ang) * (r * 1.95), horizonY + Math.Sin(ang) * (r * 1.95)));
        }

        // Horizon line
        var hPen = new Pen(lineBrush, Math.Max(1.2, size * 0.085), lineCap: PenLineCap.Round);
        ctx.DrawLine(hPen, new Point(center.X - size * 0.44, horizonY + 1.2), new Point(center.X + size * 0.44, horizonY + 1.2));

        // Up or down arrow above half-sun
        var arrowPen = new Pen(lineBrush, Math.Max(1.1, size * 0.08), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var topY = center.Y - size * 0.40;
        var botY = center.Y - size * 0.12;
        ctx.DrawLine(arrowPen, new Point(center.X, topY), new Point(center.X, botY));
        var headW = size * 0.14;
        if (isSunrise)
        {
            ctx.DrawLine(arrowPen, new Point(center.X - headW, topY + headW), new Point(center.X, topY));
            ctx.DrawLine(arrowPen, new Point(center.X + headW, topY + headW), new Point(center.X, topY));
        }
        else
        {
            ctx.DrawLine(arrowPen, new Point(center.X - headW, botY - headW), new Point(center.X, botY));
            ctx.DrawLine(arrowPen, new Point(center.X + headW, botY - headW), new Point(center.X, botY));
        }
    }

    public static void DrawSun(DrawingContext ctx, Point c, double r, IBrush brush)
    {
        ctx.DrawEllipse(brush, null, c, r, r);
        var rayPen = new Pen(brush, Math.Max(1.1, r * 0.34), lineCap: PenLineCap.Round);
        for (var i = 0; i < 8; i++)
        {
            var rad = i * Math.PI / 4.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            ctx.DrawLine(
                rayPen,
                new Point(c.X + cos * (r * 1.42), c.Y + sin * (r * 1.42)),
                new Point(c.X + cos * (r * 1.88), c.Y + sin * (r * 1.88)));
        }
    }

    public static void DrawCloud(DrawingContext ctx, Point c, double size, IBrush brush)
    {
        var rMain = size * 0.25;
        var rLeft = size * 0.18;
        var rRight = size * 0.19;
        var baseY = c.Y + size * 0.16;

        ctx.DrawEllipse(brush, null, new Point(c.X - size * 0.20, baseY - rLeft * 0.85), rLeft, rLeft);
        ctx.DrawEllipse(brush, null, new Point(c.X + size * 0.02, baseY - rMain * 1.05), rMain, rMain);
        ctx.DrawEllipse(brush, null, new Point(c.X + size * 0.24, baseY - rRight * 0.80), rRight, rRight);
        ctx.DrawRectangle(
            brush,
            null,
            new RoundedRect(new Rect(c.X - size * 0.36, baseY - size * 0.16, size * 0.76, size * 0.20), size * 0.10));
    }

    public static FormattedText MakeText(string text, double size, FontWeight weight, IBrush brush) =>
        new(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, weight),
            size,
            brush);
}

internal readonly record struct MoonPhaseInfo(
    double Phase,
    int IlluminationPercent,
    string PhaseNameZh,
    string MoonriseText,
    string MoonsetText);

internal static class MoonHelper
{
    private const double SynodicMonth = 29.53058867;
    private static readonly DateTime KnownNewMoonUtc = new(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc);
    private static readonly ConcurrentDictionary<string, WriteableBitmap> BitmapCache = new();

    public static MoonPhaseInfo ComputeForDate(DateTime localDate, double latitude = 0.0, double longitude = 0.0)
    {
        var utc = localDate.Kind == DateTimeKind.Utc ? localDate : localDate.ToUniversalTime();
        var daysSince = (utc - KnownNewMoonUtc).TotalDays;
        var phase = ((daysSince % SynodicMonth) + SynodicMonth) % SynodicMonth / SynodicMonth; // 0=New, 0.5=Full

        var illumination = (int)Math.Round((1.0 - Math.Cos(phase * 2.0 * Math.PI)) * 50.0);
        var name = GetPhaseNameZh(phase);

        // Accurate mean lunar transit / rise / set approximation shifted by lunar phase (~48.8 min/day)
        // New moon rises ~06:00, sets ~18:00; each 1.0 of phase shifts by +24h.
        var baseRiseHours = (6.0 + phase * 24.0) % 24.0;
        var daySpanHours = 12.15 + Math.Sin((localDate.DayOfYear - 80) * 2.0 * Math.PI / 365.25) * Math.Clamp(latitude / 45.0, -1.0, 1.0) * 1.1;
        var baseSetHours = (baseRiseHours + daySpanHours) % 24.0;

        return new MoonPhaseInfo(
            Phase: phase,
            IlluminationPercent: Math.Clamp(illumination, 0, 100),
            PhaseNameZh: name,
            MoonriseText: FormatHours(baseRiseHours),
            MoonsetText: FormatHours(baseSetHours));
    }

    private static string FormatHours(double hours)
    {
        var totalMins = (int)Math.Round(((hours % 24.0) + 24.0) % 24.0 * 60.0) % (24 * 60);
        return $"{totalMins / 60:D2}:{totalMins % 60:D2}";
    }

    public static string GetPhaseNameZh(double phase)
    {
        if (phase < 0.03 || phase >= 0.97) return "新月";
        if (phase < 0.22) return "蛾眉月";
        if (phase < 0.28) return "上弦月";
        if (phase < 0.47) return "盈凸月";
        if (phase < 0.53) return "满月";
        if (phase < 0.72) return "亏凸月";
        if (phase < 0.78) return "下弦月";
        return "残月";
    }

    /// <summary>
    /// Renders a cached photorealistic procedural lunar sphere with craters, maria, spherical limb darkening,
    /// and accurate phase terminator shading.
    /// </summary>
    public static WriteableBitmap GetOrCreateMoonBitmap(int diameterPx, double phase, VisualMode mode, Color tintColor)
    {
        var size = Math.Clamp(diameterPx, 18, 220);
        var qPhase = (int)Math.Round(phase * 72.0) % 72;
        var tintKey = mode == VisualMode.Tinted ? $"{tintColor.R:X2}{tintColor.G:X2}{tintColor.B:X2}" : mode.ToString();
        var cacheKey = $"{size}_{qPhase}_{tintKey}";

        if (BitmapCache.Count > 240)
        {
            var evicted = new List<WriteableBitmap>();
            foreach (var key in BitmapCache.Keys.ToList())
            {
                if (BitmapCache.TryRemove(key, out var oldBmp))
                    evicted.Add(oldBmp);
            }
            if (evicted.Count > 0)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    foreach (var bmp in evicted)
                    {
                        try { bmp.Dispose(); } catch { }
                    }
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
        }

        return BitmapCache.GetOrAdd(cacheKey, _ => BuildMoonBitmap(size, qPhase / 72.0, mode, tintColor));
    }

    private static WriteableBitmap BuildMoonBitmap(int size, double phase, VisualMode mode, Color tintColor)
    {
        var bmp = new WriteableBitmap(
            new PixelSize(size, size),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        // Sun direction vector in view space for Northern Hemisphere lunar phase
        // phase 0.0 = New (sun behind, z=-1), 0.25 = First Quarter (sun right, x=+1),
        // 0.50 = Full (sun front, z=+1), 0.75 = Last Quarter (sun left, x=-1)
        var theta = phase * 2.0 * Math.PI;
        var sunX = Math.Sin(theta);
        var sunY = -0.10;
        var sunZ = -Math.Cos(theta);
        var sLen = Math.Sqrt(sunX * sunX + sunY * sunY + sunZ * sunZ);
        sunX /= sLen;
        sunY /= sLen;
        sunZ /= sLen;

        var pixels = new byte[size * size * 4];
        var half = size * 0.5;
        var rad = half - 1.0;

        for (var y = 0; y < size; y++)
        {
            var ny = (y + 0.5 - half) / rad;
            for (var x = 0; x < size; x++)
            {
                var nx = (x + 0.5 - half) / rad;
                var r2 = nx * nx + ny * ny;
                if (r2 > 1.05) continue;

                var dist = Math.Sqrt(r2);
                var edgeAlpha = Math.Clamp((1.0 - dist) * rad + 0.5, 0.0, 1.0);
                if (edgeAlpha <= 0.001) continue;

                var nz = Math.Sqrt(Math.Max(0.0, 1.0 - Math.Min(1.0, r2)));

                // Procedural lunar albedo: highlands + dark maria + fine craters
                var albedo = ComputeLunarAlbedo(nx, ny);

                // Spherical illumination + gentle terminator transition + subtle earthshine on dark limb
                var ndotl = nx * sunX + ny * sunY + nz * sunZ;
                var lit = SmoothStep(-0.08, 0.22, ndotl) * (0.28 + 0.72 * Math.Pow(Math.Max(0.0, ndotl), 0.52));
                var limb = 0.78 + 0.22 * Math.Pow(nz, 0.35);
                var earthshine = 0.13 * limb;
                var lum = Math.Clamp((earthshine + lit * 0.94 * limb) * albedo, 0.04, 1.0);

                double rC, gC, bC;
                if (mode == VisualMode.Tinted)
                {
                    var tr = tintColor.R / 255.0;
                    var tg = tintColor.G / 255.0;
                    var tb = tintColor.B / 255.0;
                    rC = lum * (0.45 + 0.55 * tr);
                    gC = lum * (0.45 + 0.55 * tg);
                    bC = lum * (0.45 + 0.55 * tb);
                }
                else
                {
                    // Authentic cool silver-blue lunar palette matching Apple Weather
                    rC = lum * 0.93;
                    gC = lum * 0.95;
                    bC = Math.Min(1.0, lum * 1.02 + 0.025 * (1.0 - lit));
                }

                var aByte = (byte)Math.Clamp((int)Math.Round(edgeAlpha * 255.0), 0, 255);
                var idx = (y * size + x) * 4;
                pixels[idx + 0] = (byte)Math.Clamp((int)Math.Round(bC * edgeAlpha * 255.0), 0, 255);
                pixels[idx + 1] = (byte)Math.Clamp((int)Math.Round(gC * edgeAlpha * 255.0), 0, 255);
                pixels[idx + 2] = (byte)Math.Clamp((int)Math.Round(rC * edgeAlpha * 255.0), 0, 255);
                pixels[idx + 3] = aByte;
            }
        }

        using var fb = bmp.Lock();
        Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        return bmp;
    }

    private static double ComputeLunarAlbedo(double x, double y)
    {
        // Multi-octave FBM noise for realistic rocky highlands
        var n1 = Fbm(x * 3.1 + 1.7, y * 3.1 + 2.3);
        var n2 = Fbm(x * 8.5 - 3.2, y * 8.5 + 1.1);
        var baseAlb = 0.78 + (n1 - 0.5) * 0.28 + (n2 - 0.5) * 0.14;

        // Major lunar maria (dark basalt basins positioned to match real near-side moon)
        baseAlb -= MareSpot(x, y, -0.32, -0.18, 0.36, 0.28, 0.26); // Oceanus Procellarum
        baseAlb -= MareSpot(x, y, -0.04, -0.34, 0.24, 0.20, 0.24); // Mare Imbrium
        baseAlb -= MareSpot(x, y, 0.22, -0.10, 0.22, 0.18, 0.25);  // Mare Serenitatis / Tranquillitatis
        baseAlb -= MareSpot(x, y, 0.42, 0.08, 0.18, 0.16, 0.22);   // Mare Fecunditatis
        baseAlb -= MareSpot(x, y, -0.18, 0.18, 0.20, 0.16, 0.18);  // Mare Nubium

        // Bright Tycho crater highland glow near southern pole
        var tychoD = Math.Sqrt((x + 0.06) * (x + 0.06) + (y - 0.52) * (y - 0.52));
        if (tychoD < 0.24)
            baseAlb += (1.0 - tychoD / 0.24) * 0.16;

        return Math.Clamp(baseAlb, 0.34, 1.06);
    }

    private static double MareSpot(double x, double y, double cx, double cy, double rx, double ry, double depth)
    {
        var dx = (x - cx) / rx;
        var dy = (y - cy) / ry;
        var d2 = dx * dx + dy * dy;
        if (d2 >= 1.4) return 0.0;
        var wobble = 0.85 + 0.30 * ValueNoise(x * 6.0 + cx * 4.0, y * 6.0 + cy * 4.0);
        var t = Math.Clamp(1.0 - Math.Sqrt(d2) / wobble, 0.0, 1.0);
        return t * t * depth;
    }

    private static double Fbm(double x, double y)
    {
        var sum = 0.0;
        var amp = 0.5;
        var freq = 1.0;
        for (var i = 0; i < 4; i++)
        {
            sum += amp * ValueNoise(x * freq, y * freq);
            freq *= 2.08;
            amp *= 0.5;
        }
        return sum;
    }

    private static double ValueNoise(double x, double y)
    {
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var ux = fx * fx * (3.0 - 2.0 * fx);
        var uy = fy * fy * (3.0 - 2.0 * fy);

        var a = Hash2D(ix, iy);
        var b = Hash2D(ix + 1, iy);
        var c = Hash2D(ix, iy + 1);
        var d = Hash2D(ix + 1, iy + 1);

        return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
    }

    private static double Hash2D(int x, int y)
    {
        unchecked
        {
            var h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
        }
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}
