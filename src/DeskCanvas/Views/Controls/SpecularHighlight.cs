using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using SkiaSharp;

namespace DeskCanvas.Views.Controls;

/// <summary>
/// Shared specular math constants retained for compatibility with liquid-glass optics.
/// </summary>
public static class SpecularRim
{
    public const double Falloff = 1.0;
    public const double ThicknessDevicePixels = 1.0;
    public const double SegmentLengthDips = 1.6;

    public static double Intensity(double normalX, double normalY, double angleDegrees, double falloff = Falloff)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        var dot = Math.Abs(normalX * Math.Cos(radians) + normalY * Math.Sin(radians));
        return falloff == 1.0 ? Math.Min(1.0, dot) : Math.Pow(dot, falloff);
    }
}

/// <summary>
/// Top &amp; bottom rounded-card edge glow for FullColor widgets, ported 1:1 from
/// HyperOSWidgets/工具/卡片背景.py (<c>GLOW = top:0.42, bottom:0.35, rim:3.5, decay_top:38, decay_bottom:18</c>,
/// calibrated at <c>REF_SHORT = 312</c>).
/// <para>
/// Runs as a GPU SKSL shader using an exact analytical rounded-box signed distance function
/// and additive (<see cref="SKBlendMode.Plus"/>) compositing so any card surface gains smooth
/// top and bottom edge illumination whose intensity scales smoothly with <see cref="Strength"/> (0–200%).
/// </para>
/// </summary>
public sealed class SpecularHighlight : Control
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<SpecularHighlight, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<double> StrengthProperty =
        AvaloniaProperty.Register<SpecularHighlight, double>(nameof(Strength), 100.0);

    public static readonly StyledProperty<double> AngleProperty =
        AvaloniaProperty.Register<SpecularHighlight, double>(nameof(Angle), 90.0);

    static SpecularHighlight()
    {
        AffectsRender<SpecularHighlight>(CornerRadiusProperty, StrengthProperty, AngleProperty);
    }

    public SpecularHighlight()
    {
        IsHitTestVisible = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BoundsProperty)
        {
            if (change.GetNewValue<Rect>() != change.GetOldValue<Rect>())
                InvalidateVisual();
        }
        else if (change.Property == IsVisibleProperty && change.GetNewValue<bool>())
        {
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged -= OnThemeChanged;
        ActualThemeVariantChanged += OnThemeChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double Strength
    {
        get => GetValue(StrengthProperty);
        set => SetValue(StrengthProperty, value);
    }

    public double Angle
    {
        get => GetValue(AngleProperty);
        set => SetValue(AngleProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 4 || h < 4) return;

        // 0..200% slider where 100% = 1.0x reference strength from 卡片背景.py
        var strength = Math.Clamp(Strength, 0.0, 200.0) / 100.0;
        if (strength <= 0.001) return;

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (!(scaling > 0.0)) scaling = 1.0;

        var radius = Math.Clamp(CornerRadius.TopLeft, 0.0, Math.Min(w, h) * 0.5);
        var isDark = ActualThemeVariant == ThemeVariant.Dark;

        context.Custom(new EdgeGlowDrawOperation(
            new Rect(0, 0, w, h),
            (float)radius,
            (float)strength,
            (float)scaling,
            isDark));
    }

    private sealed class EdgeGlowDrawOperation : ICustomDrawOperation
    {
        // Exact analytical rounded-box SDF implementation of HyperOSWidgets/工具/卡片背景.py:
        //   GLOW = dict(top=0.42, bottom=0.35, rim=3.5, decay_top=38.0, decay_bottom=18.0)
        //   REF_SHORT = 312.0
        private const string EdgeGlowSksl = """
            uniform float2 uSize;
            uniform float uRadius;
            uniform float uStrength;

            half4 main(float2 coord) {
                float2 halfSize = uSize * 0.5;
                float r = min(uRadius, min(halfSize.x, halfSize.y));
                float2 p = abs(coord - halfSize) - (halfSize - float2(r));
                float sd = length(max(p, 0.0)) + min(max(p.x, p.y), 0.0) - r;
                if (sd > 0.0) return half4(0.0);

                float d = -sd;
                float scale = max(min(uSize.x, uSize.y) / 312.0, 0.15);
                float rim = max(0.5, 3.5 * scale);
                float decayTop = max(1.0, 38.0 * scale);
                float decayBot = max(1.0, 18.0 * scale);

                float rimFactor = exp(-d / rim);
                float wTop = exp(-coord.y / decayTop);
                float wBot = exp(-(max(0.0, uSize.y - 1.0 - coord.y)) / decayBot);

                float g = clamp((0.42 * wTop + 0.35 * wBot) * uStrength * rimFactor, 0.0, 1.0);
                // Additive RGB with 0 alpha preserves card alpha while brightening RGB identically to
                // min(255, rgb + g * 255) in 卡片背景.py.
                return half4(g, g, g, 0.0);
            }
            """;

        private static readonly Lazy<SKRuntimeEffect?> SharedEffect = new(() =>
        {
            try
            {
                return SKRuntimeEffect.CreateShader(EdgeGlowSksl, out _);
            }
            catch
            {
                return null;
            }
        });

        private readonly float radius;
        private readonly float strength;
        private readonly float scaling;
        private readonly bool isDark;

        public Rect Bounds { get; }

        public EdgeGlowDrawOperation(Rect bounds, float radius, float strength, float scaling, bool isDark)
        {
            Bounds = bounds;
            this.radius = radius;
            this.strength = strength;
            this.scaling = scaling;
            this.isDark = isDark;
        }

        public bool HitTest(Point p) => false;
        public void Dispose() { }

        public bool Equals(ICustomDrawOperation? other) =>
            other is EdgeGlowDrawOperation o
            && Bounds == o.Bounds
            && Math.Abs(radius - o.radius) < 0.01f
            && Math.Abs(strength - o.strength) < 0.001f
            && Math.Abs(scaling - o.scaling) < 0.001f
            && isDark == o.isDark;

        public override bool Equals(object? obj) => obj is ICustomDrawOperation other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Bounds, radius, strength, scaling, isDark);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;

            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;

            var w = (float)Bounds.Width;
            var h = (float)Bounds.Height;
            var cardRect = new SKRect(0, 0, w, h);
            using var cardRRect = new SKRoundRect(cardRect, radius, radius);

            canvas.Save();
            canvas.ClipRoundRect(cardRRect, SKClipOperation.Intersect, antialias: true);

            var effect = SharedEffect.Value;
            if (effect != null)
            {
                var uniforms = new SKRuntimeEffectUniforms(effect)
                {
                    ["uSize"] = new[] { w, h },
                    ["uRadius"] = radius,
                    ["uStrength"] = strength,
                };
                using var shader = effect.ToShader(uniforms);
                if (shader != null)
                {
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Shader = shader,
                        BlendMode = SKBlendMode.Plus,
                    };
                    canvas.DrawRoundRect(cardRRect, paint);
                    canvas.Restore();
                    return;
                }
            }

            // Fallback if runtime SKSL is unavailable: top + bottom edge rim strokes
            var px = 1f / scaling;
            var halfPx = 0.5f * px;
            var rimRect = new SKRect(halfPx, halfPx, w - halfPx, h - halfPx);
            using var rimRRect = new SKRoundRect(rimRect, MathF.Max(0f, radius - halfPx), MathF.Max(0f, radius - halfPx));
            var topAlpha = (byte)Math.Clamp((int)MathF.Round(0.42f * 255f * strength), 0, 255);
            var botAlpha = (byte)Math.Clamp((int)MathF.Round(0.35f * 255f * strength), 0, 255);
            using var grad = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(0, h),
                [
                    new SKColor(255, 255, 255, topAlpha),
                    new SKColor(255, 255, 255, 0),
                    new SKColor(255, 255, 255, 0),
                    new SKColor(255, 255, 255, botAlpha),
                ],
                [0.0f, 0.18f, 0.88f, 1.0f],
                SKShaderTileMode.Clamp);
            using var fallbackPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = MathF.Max(1.5f, 2.2f * px),
                Shader = grad,
                BlendMode = SKBlendMode.Plus,
            };
            canvas.DrawRoundRect(rimRRect, fallbackPaint);
            canvas.Restore();
        }
    }
}
