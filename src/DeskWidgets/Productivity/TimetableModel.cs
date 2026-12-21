namespace DeskWidgets.Models;

public sealed record TimetableModel
{
    public bool ShowRoom { get; init; } = true;
    public bool ShowTeacher { get; init; } = false;
    public bool ShowWeekend { get; init; } = true;
}
