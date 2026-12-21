using Avalonia;

namespace DeskWidgets.Helpers;

/// <summary>
/// Reusable hit-region tracker for custom-drawn widgets.
/// Replaces per-widget ad-hoc <c>List&lt;(Rect, T)&gt;</c> hit-test loops and hover/click state boilerplate.
/// </summary>
internal sealed class HitRegionTracker<TKey>(int initialCapacity = 8) where TKey : notnull
{
    private readonly List<(Rect Bounds, TKey Key)> regions = new(initialCapacity);
    private readonly EqualityComparer<TKey> comparer = EqualityComparer<TKey>.Default;

    public bool HasHovered { get; private set; }
    public TKey? HoveredKey { get; private set; }

    public void Clear() => regions.Clear();

    public void Add(Rect bounds, TKey key) => regions.Add((bounds, key));

    /// <summary>Returns the topmost hit region key (last-drawn wins), or default if none.</summary>
    public bool TryHitTest(Point point, out TKey key)
    {
        for (var i = regions.Count - 1; i >= 0; i--)
        {
            if (regions[i].Bounds.Contains(point))
            {
                key = regions[i].Key;
                return true;
            }
        }

        key = default!;
        return false;
    }

    /// <summary>Updates hover state for a pointer move; returns true if hover target changed.</summary>
    public bool UpdateHover(Point point)
    {
        if (TryHitTest(point, out var hit))
        {
            if (HasHovered && comparer.Equals(HoveredKey!, hit))
                return false;
            HasHovered = true;
            HoveredKey = hit;
            return true;
        }

        return ClearHover();
    }

    /// <summary>Clears hover state; returns true if something was previously hovered.</summary>
    public bool ClearHover()
    {
        if (!HasHovered) return false;
        HasHovered = false;
        HoveredKey = default;
        return true;
    }

    public bool IsHovered(TKey key) => HasHovered && comparer.Equals(HoveredKey!, key);
}
