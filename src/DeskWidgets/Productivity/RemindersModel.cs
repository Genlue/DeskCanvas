namespace DeskWidgets.Models;

public record RemindersModel
{
    public string ListTitle { get; init; } = "提醒事项";
    public bool ShowCompleted { get; init; } = false;
}
