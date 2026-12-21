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
}
