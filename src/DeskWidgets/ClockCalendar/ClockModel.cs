namespace DeskWidgets.Models;

public record ClockModel
{
    public string? TimeZoneId { get; init; }
    public bool ShowSecondHand { get; init; } = true;
}
