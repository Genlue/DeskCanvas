namespace DeskWidgets.Models;

public record CalendarModel
{
    public bool ShowLunar { get; init; } = true;
    public string FirstDayOfWeek { get; init; } = "Sunday";
    public bool HollowTodayNumber { get; init; } = true;
}
