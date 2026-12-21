using System;
using SkiaSharp;

namespace DeskCanvas.Services.LiquidGlass;

/// <summary>
/// What a liquid-glass surface samples: either a single bitmap (a plain backdrop, sampled at
/// level 0) or a packed mip atlas produced by <see cref="LiquidGlassAtlas"/>, plus where it sits
/// in the destination's coordinate space and how its base texels relate to destination pixels.
/// <para>
/// This is deliberately the whole of the backdrop contract. It is not "the wallpaper" or "the
/// desktop" or "a capture" — a host can pass a region of the desktop, a photo, a render target
/// readback, a gradient baked to a bitmap, or a two-texel strip it wants stretched. The pass only
/// ever needs <c>level0Texel = (Origin + p) * Scale</c> and, when an atlas is attached, the level
/// rectangles that map that coordinate into the packed bitmap.
/// </para>
/// <para>
/// <b>Ownership:</b> the pass borrows <see cref="Bitmap"/> for the duration of the call and never
/// disposes it. The caller owns it — a snapshot's lease, a cache entry, a local `using`.
/// </para>
/// </summary>
public readonly record struct LiquidGlassBackdrop
{
    /// <summary>A plain single-level backdrop (no mip atlas).</summary>
    public LiquidGlassBackdrop(SKBitmap bitmap, SKPoint origin, float scale)
        : this(bitmap, origin, scale, null, default, 0)
    {
    }

    public LiquidGlassBackdrop(SKBitmap bitmap, float originX, float originY, float scale)
        : this(bitmap, new SKPoint(originX, originY), scale)
    {
    }

    /// <summary>A packed mip-atlas backdrop; see <see cref="LiquidGlassAtlas"/>.</summary>
    public LiquidGlassBackdrop(SKBitmap bitmap, SKPoint origin, float scale,
        SKRect[]? levelRects, SKSize baseSize, int lastLevel)
    {
        Bitmap = bitmap ?? throw new ArgumentNullException(nameof(bitmap));
        Origin = origin;
        Scale = scale > 0f ? scale : 1f;
        LevelRects = levelRects;
        BaseSize = baseSize.Width > 0 && baseSize.Height > 0
            ? baseSize
            : new SKSize(bitmap.Width, bitmap.Height);
        LastLevel = levelRects is { Length: > 0 } ? Math.Clamp(lastLevel, 0, levelRects.Length - 1) : 0;
    }

    /// <summary>The pixels to refract. Borrowed, never disposed by the pass.</summary>
    public SKBitmap Bitmap { get; }

    /// <summary>Position of the destination's local (0,0) inside the bitmap's coordinate space.</summary>
    public SKPoint Origin { get; }

    /// <summary>Base-level backdrop texels per destination pixel (背景采样精度, i.e. the sampling resolution).</summary>
    public float Scale { get; }

    /// <summary>Packed level rectangles in atlas pixel coordinates, or null for a single-level bitmap.</summary>
    public SKRect[]? LevelRects { get; }

    /// <summary>Pixel size of level 0 (the sharp base); equals the bitmap size for a single-level backdrop.</summary>
    public SKSize BaseSize { get; }

    /// <summary>Highest valid level index in <see cref="LevelRects"/> (0 for a single-level backdrop).</summary>
    public int LastLevel { get; }

    /// <summary>True when a packed mip atlas is attached.</summary>
    public bool HasAtlas => LevelRects is { Length: > 0 };

    /// <summary>
    /// An optional pre-built child shader for <see cref="Bitmap"/>, owned by the caller and never
    /// disposed by the pass. Passing the same instance every frame is what keeps the Atlas texture
    /// resident on the GPU: <see cref="SKBitmap.ToShader"/> creates a fresh raster image each call,
    /// so a material rebuilt per frame would otherwise re-upload the whole backdrop every draw.
    /// </summary>
    public SKShader? ContentShader { get; init; }

    /// <summary>Size of the sampled area in destination (render) pixels.</summary>
    public SKSize SizeInDestinationPixels => new(BaseSize.Width / Scale, BaseSize.Height / Scale);

    /// <summary>Map a destination-space point to a base-level texel coordinate.</summary>
    public SKPoint ToTexel(SKPoint destination) =>
        new((Origin.X + destination.X) * Scale, (Origin.Y + destination.Y) * Scale);
}
