namespace DeskWidgets.Models;

public sealed class CalculatorModel
{
    public int DecimalPlaces { get; set; } = 6;
    public bool UseThousandsSeparator { get; set; } = true;
    public int MaxHistoryItems { get; set; } = 30;
    public bool ClickHistoryToCopy { get; set; } = false;
    public string DefaultAngleMode { get; set; } = "DEG";
}
