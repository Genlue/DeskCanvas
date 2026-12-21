namespace DeskWidgets.Models;

public sealed class ClipboardModel
{
    /// <summary>
    /// Display filter for this widget only (never alters global Clipboard app capture settings):
    /// "All" | "Pinned" | "Text" | "Images" | "Files"
    /// </summary>
    public string DisplayFilter { get; set; } = "All";

    /// <summary>Show relative timestamps on clipboard rows.</summary>
    public bool ShowTimestamp { get; set; } = true;

    /// <summary>Clicking an item directly copies it; clicking header or empty area opens the GlassDesign Clipboard app.</summary>
    public bool ClickItemToCopy { get; set; } = true;
}
