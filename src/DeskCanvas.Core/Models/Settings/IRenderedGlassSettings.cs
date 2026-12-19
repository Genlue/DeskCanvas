namespace DeskCanvas.Core.Models.Settings;

/// <summary>
/// The infrastructure-level part of a wallpaper-sampled glass material: the fields the
/// sampling pipeline itself consumes, independent of the optical recipe drawn on top.
/// <para>
/// <see cref="LiquidGlassSettings"/> implements this so the shared machinery — the backdrop atlas
/// cache, the wallpaper alignment offsets and the live sampler — reads the active material through
/// <see cref="Theme.EffectiveGlass"/> without branching per surface everywhere.
/// </para>
/// </summary>
public interface IRenderedGlassSettings
{
    /// <summary>
    /// The resolution the shared backdrop atlas is built at, as a percentage of the desktop's
    /// native pixels (100 = native pixels).
    /// </summary>
    double BackdropClarity { get; }

    /// <summary>Manual wallpaper alignment offset in DIPs, horizontal.</summary>
    double WallpaperOffsetX { get; }

    /// <summary>Manual wallpaper alignment offset in DIPs, vertical.</summary>
    double WallpaperOffsetY { get; }

    /// <summary>Continuously sample the desktop; false freezes the latest frame.</summary>
    bool LiveSampling { get; }

    /// <summary>Target sampling interval in milliseconds; frames are dropped under load.</summary>
    int LiveSamplingInterval { get; }
}
