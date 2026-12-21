namespace DeskWidgets.Models;

public sealed class FolderModel
{
    public List<string> Items { get; set; } = [];
    public string Title { get; set; } = string.Empty;
    public bool ShowTitle { get; set; } = false;
    public bool ShowNames { get; set; } = true;
    public bool HideExtensions { get; set; } = false;
    public string LayoutMode { get; set; } = "Grid"; // "Grid" | "List"
    public int Columns { get; set; } = 0; // 0 = auto based on widget width
    public double IconSize { get; set; } = 42;
    public int Padding { get; set; } = 12;
    public string? WatchFolder { get; set; }
    public bool ShowHiddenFiles { get; set; } = false;
    public bool HideSubfolders { get; set; } = false;
    public string WatchSortBy { get; set; } = "Name"; // "Name" | "Modified" | "Created"
    public bool DirectoriesFirst { get; set; } = true;
    public bool SortDescending { get; set; } = false;

    /// <summary>Optional custom display names keyed by item path (or URL).</summary>
    public Dictionary<string, string>? CustomNames { get; set; }

    /// <summary>Vertical spacing between rows / tiles, in pixels (0-24).</summary>
    public int RowSpacing { get; set; } = 4;

    /// <summary>"Auto" = rows stretch to fill the available height; "Fixed" = constant row height.</summary>
    public string RowLayout { get; set; } = "Auto";

    /// <summary>Font size of item names, in pixels.</summary>
    public double FontSize { get; set; } = 12;

    /// <summary>Whether item names use a bold font.</summary>
    public bool BoldNames { get; set; } = false;

    /// <summary>Whether the header title uses a bold font.</summary>
    public bool BoldTitle { get; set; } = true;

    /// <summary>Horizontal title offset as a percentage of the free room (0 = left, 100 = right-most).</summary>
    public double TitleOffsetX { get; set; } = 0;

    /// <summary>Maximum number of lines an item name may wrap to (1-4).</summary>
    public int MaxNameLines { get; set; } = 2;

    /// <summary>Maximum characters per name line (0 = no limit).</summary>
    public int MaxNameChars { get; set; } = 0;

    /// <summary>Allow names to break at camel-case boundaries.</summary>
    public bool CamelCaseWrap { get; set; } = false;

    /// <summary>Whether the vertical scrollbar is shown when the content overflows.</summary>
    public bool ShowScrollbar { get; set; } = true;

    /// <summary>Pointer-hover zoom of an item tile, in percent (100 = none, 150 = max).</summary>
    public double HoverZoom { get; set; } = 100;
}
