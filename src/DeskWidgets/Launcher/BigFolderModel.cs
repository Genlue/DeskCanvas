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

    /// <summary>Optional custom display names keyed by item path (or URL).</summary>
    public Dictionary<string, string>? CustomNames { get; set; }

    /// <summary>Pointer-hover zoom of a collapsed grid icon, in percent (100 = none, 150 = max).</summary>
    public double HoverZoom { get; set; } = 100;

    /// <summary>Columns of the in-place expanded view (0 = automatic, 1-10 = fixed).</summary>
    public int PopupColumns { get; set; } = 0;

    /// <summary>Spacing between tiles of the expanded view, in pixels.</summary>
    public int PopupSpacing { get; set; } = 8;

    /// <summary>Padding around the content of the expanded view, in pixels.</summary>
    public int PopupPadding { get; set; } = 14;
}
