namespace DeskWidgets.Models;

public sealed record WorldClockCity(
    string DisplayName,
    string ShortCode,
    string TimeZoneId);

public record WorldClockModel
{
    public List<WorldClockCity> Cities { get; init; } =
    [
        new("库比蒂诺", "CUP", "Pacific Standard Time"),
        new("东京", "东京", "Tokyo Standard Time"),
        new("悉尼", "悉尼", "AUS Eastern Standard Time"),
        new("巴黎", "巴黎", "Romance Standard Time"),
    ];
}
