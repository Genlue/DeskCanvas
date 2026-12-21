namespace DeskWidgets.Models;

public sealed class HitokotoModel
{
    /// <summary>Legacy single-category setting ("all" | "a".."l"). Kept for backwards compatibility.</summary>
    public string Category { get; set; } = "all";

    /// <summary>Multi-select category codes (e.g. ["a", "d"]); empty / null means all categories.</summary>
    public List<string>? Categories { get; set; } = new();

    public int RefreshMinutes { get; set; } = 30;
    public int MinLength { get; set; } = 0;
    public int MaxLength { get; set; } = 45;
    public string CustomApiUrl { get; set; } = "";
    /// <summary>"ModernQuote" | "PoeticCenter" | "MinimalCard"</summary>
    public string StyleMode { get; set; } = "ModernQuote";
    public bool IsFrameless { get; set; } = false;
    public bool AutoHideActions { get; set; } = true;
    public bool ShowCategoryBadge { get; set; } = true;
    public bool ShowSource { get; set; } = true;
    public bool ShowLikeCount { get; set; } = true;
    public string? FontFamily { get; set; } = null;
    public int FontSize { get; set; } = 0;
    public bool ClickToRefresh { get; set; } = true;
}
