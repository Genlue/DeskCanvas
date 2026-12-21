namespace DeskWidgets.Models;

public sealed class BigFolderModel
{
    public List<string> Items { get; set; } = [];
    public string FolderName { get; set; } = "大文件夹";
    public string Density { get; set; } = "Sparse"; // "Sparse" | "Dense" | "Custom"
    public int CustomColumns { get; set; } = 3;
    public int CustomRows { get; set; } = 3;
    public int Padding { get; set; } = 12;
    public int Spacing { get; set; } = 10;
    public int ExpandedIconSize { get; set; } = 46;
    public bool ExpandedShowNames { get; set; } = true;
    public bool ExpandedHideExtensions { get; set; } = true;
}
