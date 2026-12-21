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

    /// <summary>Maximum number of clipboard entries kept in history (clamped to 5–100 when applied to the monitor).</summary>
    public int MaxHistoryCount { get; set; } = 20;

    /// <summary>Capture copied text and links into clipboard history.</summary>
    public bool CaptureText { get; set; } = true;

    /// <summary>Capture copied images into clipboard history.</summary>
    public bool CaptureImages { get; set; } = true;

    /// <summary>Capture copied files into clipboard history.</summary>
    public bool CaptureFiles { get; set; } = true;
}
