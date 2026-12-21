namespace DeskWidgets.Models;

public enum StorageDisplayMode
{
    ProgressBarList = 0,
    RingDashboard = 1,
}

public enum StorageTextFormat
{
    FreeSpace = 0,
    UsedAndTotal = 1,
    Percentage = 2,
}

public sealed class StorageModel
{
    public StorageDisplayMode DisplayMode { get; set; } = StorageDisplayMode.ProgressBarList;
    public StorageTextFormat TextFormat { get; set; } = StorageTextFormat.FreeSpace;
    public bool ShowHeader { get; set; } = true;
    public bool ShowRemovableDrives { get; set; } = true;
    public bool ShowNetworkDrives { get; set; } = false;
    public bool UseWarningColors { get; set; } = true;
    public bool DoubleClickToOpen { get; set; } = true;
    public List<string>? HiddenDrives { get; set; }
}
