namespace DeskWidgets.Models;

public sealed class PhotoModel
{
    public string FolderPath { get; set; } = string.Empty;
    public string ImagePath { get; set; } = string.Empty;
    public int IntervalSeconds { get; set; } = 10;
    public string PlayOrder { get; set; } = "Sequential"; // "Sequential" | "Random"
    public string FitMode { get; set; } = "Fill";         // "Fill" | "Fit"
    public bool ShowCaption { get; set; } = false;
    public bool ClickToNext { get; set; } = true;
    public bool DoubleClickToOpen { get; set; } = true;
}
