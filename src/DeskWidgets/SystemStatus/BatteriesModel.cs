using DeskWidgets.Services;

namespace DeskWidgets.Models;

public record BatteriesModel
{
    public bool ShowPeripherals { get; init; } = true;
    public bool ShowPercentage { get; init; } = true;
    public bool ShowRemainingTime { get; init; } = true;
    public bool ShowPercentageInSmallSingle { get; init; } = true;
    public Dictionary<string, DeviceKind>? DeviceTypeOverrides { get; init; }
}
