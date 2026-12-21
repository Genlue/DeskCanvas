namespace DeskWidgets.Models;

public sealed class PhotoModel
{
    public string FolderPath { get; set; } = string.Empty;
    public string ImagePath { get; set; } = string.Empty;

    /// <summary>Explicit photo list (takes priority over FolderPath / ImagePath when non-empty).</summary>
    public List<PhotoItem> Items { get; set; } = new();

    /// <summary>Index into <see cref="Items"/> of the photo to show after a settings refresh.</summary>
    public int CurrentIndex { get; set; } = 0;

    public int IntervalSeconds { get; set; } = 10;
    public string PlayOrder { get; set; } = "Sequential"; // "Sequential" | "Random" | "Fixed"
    public string FitMode { get; set; } = "Fill";         // "Fill" | "Fit" | "CustomCrop"
    public bool ShowCaption { get; set; } = false;
    public double CornerRadius { get; set; } = 0;         // 0 = follow theme, otherwise 0–48 px
    public bool IsFrameless { get; set; } = false;
    public bool ClickToNext { get; set; } = true;
    public bool DoubleClickToOpen { get; set; } = true;
}

/// <summary>One entry of the photo list, carrying its own manual crop/rotation parameters.</summary>
public sealed class PhotoItem
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double CropX { get; set; } = 0.5;     // 0.0 (left) ~ 1.0 (right), 0.5 = center
    public double CropY { get; set; } = 0.5;     // 0.0 (top) ~ 1.0 (bottom), 0.5 = center
    public double Zoom { get; set; } = 1.0;      // 1.0x ~ 3.0x
    public int RotateAngle { get; set; } = 0;    // 0 / 90 / 180 / 270 (clockwise)
}
