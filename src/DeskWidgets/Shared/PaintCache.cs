using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace DeskWidgets.Helpers;

/// <summary>
/// Zero-GC cache for immutable Avalonia brushes and pens used inside <c>Render(DrawingContext)</c>.
/// Eliminates per-frame <c>new SolidColorBrush(...)</c> / <c>new Pen(...)</c> heap allocations across all widgets.
/// </summary>
internal static class PaintCache
{
    private readonly record struct PenKey(uint Argb, int ThicknessMilli, PenLineCap LineCap, PenLineJoin LineJoin);

    private static readonly ConcurrentDictionary<uint, ImmutableSolidColorBrush> Brushes = new();
    private static readonly ConcurrentDictionary<PenKey, ImmutablePen> Pens = new();

    private const int MaxBrushEntries = 1024;
    private const int MaxPenEntries = 1024;

    public static ImmutableSolidColorBrush Brush(Color color)
    {
        var key = color.ToUInt32();
        if (Brushes.TryGetValue(key, out var cached))
            return cached;

        if (Brushes.Count >= MaxBrushEntries)
            Brushes.Clear();

        return Brushes.GetOrAdd(key, _ => new ImmutableSolidColorBrush(color));
    }

    public static ImmutableSolidColorBrush Brush(Color color, double alpha) =>
        Brush(WidgetHelper.WithAlpha(color, alpha));

    public static ImmutablePen Pen(
        Color color,
        double thickness = 1.0,
        PenLineCap lineCap = PenLineCap.Flat,
        PenLineJoin lineJoin = PenLineJoin.Miter)
    {
        var thicknessMilli = Math.Max(1, (int)Math.Round(thickness * 1000.0));
        var key = new PenKey(color.ToUInt32(), thicknessMilli, lineCap, lineJoin);
        if (Pens.TryGetValue(key, out var cached))
            return cached;

        if (Pens.Count >= MaxPenEntries)
            Pens.Clear();

        return Pens.GetOrAdd(key, _ => new ImmutablePen(
            Brush(color),
            thicknessMilli / 1000.0,
            lineCap: lineCap,
            lineJoin: lineJoin));
    }

    public static ImmutablePen Pen(
        Color color,
        double alpha,
        double thickness = 1.0,
        PenLineCap lineCap = PenLineCap.Flat,
        PenLineJoin lineJoin = PenLineJoin.Miter) =>
        Pen(WidgetHelper.WithAlpha(color, alpha), thickness, lineCap, lineJoin);

    public static void Clear()
    {
        Brushes.Clear();
        Pens.Clear();
    }
}
