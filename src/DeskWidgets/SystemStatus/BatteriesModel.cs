namespace DeskWidgets.Models;

public record BatteriesModel
{
    public bool ShowPeripherals { get; init; } = true;
    public bool ShowPercentageInSmallSingle { get; init; } = true;
}
