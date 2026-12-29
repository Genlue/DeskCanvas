using System;
using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DeskCanvas.Services;

/// <summary>
/// Captures a <see cref="Visual"/> into a <see cref="RenderTargetBitmap"/> at an arbitrary
/// physical scale factor while keeping the bitmap's declared DPI at 96.
/// </summary>
/// <remarks>
/// Works around two severe bugs in Avalonia 12.1.4 whenever a <see cref="RenderTargetBitmap"/>
/// is created with <c>Dpi != (96, 96)</c>:
/// <list type="number">
/// <item>
/// <c>Avalonia.Skia.DrawingContextImpl</c> stores the DPI scale in <c>_postTransform</c>,
/// <c>RestoreCanvas()</c> clears <c>_currentTransform = null</c> on every <c>PopClip</c> /
/// <c>PopGeometryClip</c> / <c>PopLayer</c> / <c>PopOpacity</c> / <c>PopOpacityMask</c> /
/// <c>PopEffect</c>, the <c>Transform</c> getter returns <c>Canvas.TotalMatrix44</c> (which
/// already includes <c>_postTransform</c>), and the setter multiplies by <c>_postTransform</c>
/// again. Every visual rendered after a clip pop (e.g. <c>NoteSingleView.markdownHost</c>,
/// nested panels/borders, or sibling visuals) gets magnified by <c>scale²</c>, <c>scale³</c>, …
/// and clipped at the right/bottom edges.
/// </item>
/// <item>
/// <c>Image.Render</c> computes <c>sourceRect</c> from <c>Bitmap.Size</c> (DIPs), while
/// <c>Bitmap.IImage.Draw</c> forwards it unscaled to <c>SKCanvas.DrawImage</c> (pixel space),
/// zooming the displayed snapshot by <c>scale</c> from (0, 0) and clipping right/bottom edges.
/// </item>
/// </list>
/// Rendering into a 96-DPI bitmap keeps <c>_postTransform == null</c> and <c>Size == PixelSize</c>,
/// while <c>ctx.PushTransform(Matrix.CreateScale(scale, scale))</c> preserves the full crisp
/// high-DPI pixel resolution with zero extra copies.
/// </remarks>
internal static class ScaledVisualRenderer
{
    private static readonly Action<DrawingContext, Visual>? ImmediateRender = ResolveImmediateRender();

    private static Action<DrawingContext, Visual>? ResolveImmediateRender()
    {
        try
        {
            var type = typeof(Visual).Assembly.GetType("Avalonia.Rendering.ImmediateRenderer");
            var method = type?.GetMethod(
                "Render",
                BindingFlags.Static | BindingFlags.Public,
                binder: null,
                types: [typeof(DrawingContext), typeof(Visual)],
                modifiers: null);
            return method is null
                ? null
                : (Action<DrawingContext, Visual>)Delegate.CreateDelegate(
                    typeof(Action<DrawingContext, Visual>), method);
        }
        catch
        {
            return null;
        }
    }

    public static RenderTargetBitmap Capture(Visual visual, double logicalWidth, double logicalHeight, double scale)
    {
        var safeScale = double.IsFinite(scale) && scale > 0 ? scale : 1.0;
        var pxW = Math.Max(1, (int)Math.Ceiling(logicalWidth * safeScale));
        var pxH = Math.Max(1, (int)Math.Ceiling(logicalHeight * safeScale));

        if (ImmediateRender is { } render)
        {
            var target = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96, 96));
            try
            {
                using (var ctx = target.CreateDrawingContext(clear: true))
                using (Math.Abs(safeScale - 1.0) > 0.0001
                    ? ctx.PushTransform(Matrix.CreateScale(safeScale, safeScale))
                    : default)
                {
                    render(ctx, visual);
                }
                return target;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }

        // Fallback if ImmediateRenderer's internal signature ever changes:
        // render at target DPI then immediately normalize to 96 DPI.
        var fallback = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * safeScale, 96 * safeScale));
        try
        {
            fallback.Render(visual);
            if (Math.Abs(safeScale - 1.0) <= 0.0001)
                return fallback;

            using (fallback)
            {
                var normalized = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96, 96));
                using (var ctx = normalized.CreateDrawingContext(clear: true))
                {
                    ctx.DrawImage(
                        fallback,
                        new Rect(0, 0, pxW, pxH),
                        new Rect(0, 0, pxW, pxH));
                }
                return normalized;
            }
        }
        catch
        {
            fallback.Dispose();
            throw;
        }
    }
}
