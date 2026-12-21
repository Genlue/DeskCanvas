namespace DeskWidgets.Models;

public sealed record WorldClockCity(
    string DisplayName,
    string ShortCode,
    string TimeZoneId);

public record WorldClockModel
{
    /// <summary>
    /// Explicit city slots chosen in settings. Empty means "follow the first 4 entries of the
    /// native Clock app's world clock list" (clock_state.json worldCities).
    /// </summary>
    public List<WorldClockCity> Cities { get; init; } = [];

    /// <summary>Fallback cities used when neither the model nor the native clock state provides any.</summary>
    public static IReadOnlyList<WorldClockCity> FallbackCities { get; } =
    [
        new("库比蒂诺", "CUP", "Pacific Standard Time"),
        new("东京", "东京", "Tokyo Standard Time"),
        new("悉尼", "悉尼", "AUS Eastern Standard Time"),
        new("巴黎", "巴黎", "Romance Standard Time"),
    ];
}
