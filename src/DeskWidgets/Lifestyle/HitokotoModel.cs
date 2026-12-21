namespace DeskWidgets.Models;

public sealed class HitokotoModel
{
    public string Category { get; set; } = "all"; // "all" | "a".."l"
    public int RefreshMinutes { get; set; } = 30;
    public bool ShowSource { get; set; } = true;
    public bool ShowCategoryBadge { get; set; } = true;
    public bool ClickToRefresh { get; set; } = true;
}
