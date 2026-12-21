namespace DeskWidgets.Models;

public record ClockModel
{
    public string? TimeZoneId { get; init; }
    public bool ShowSecondHand { get; init; } = true;
    public bool ShowDate { get; init; } = false;
    public bool Use24Hours { get; init; } = true;
}
